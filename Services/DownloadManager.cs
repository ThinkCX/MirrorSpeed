using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using MirrorSpeed.Models;
using MirrorSpeed.ViewModels;

namespace MirrorSpeed.Services;

/// <summary>
/// 下载调度器：最多同时执行 2 个任务；小文件/无 Range 走单流，大文件且已验证 Range 时走默认 8 段并发。
/// 支持 SHA-256 校验、429/Retry-After 重试、持续低速切换、失败换源和暂停/继续。
/// </summary>
public sealed class DownloadManager
{
    private readonly Func<AppSettings> _settingsProvider;
    private readonly DownloadOptions _options;
    private readonly HttpClient _http;
    private readonly HttpRetryPolicy _retry;
    private readonly SemaphoreSlim _gate;
    private readonly object _ctsLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _cts = new();
    private readonly HashSet<string> _discardOnCancel = new();

    public ObservableCollection<DownloadTask> Tasks { get; } = new();

    public event Action<DownloadTask>? TaskEnqueued;
    public event Action<DownloadTask>? TaskFinished;

    public DownloadManager(Func<AppSettings> settingsProvider, DownloadOptions? options = null)
    {
        _settingsProvider = settingsProvider;
        _options = options ?? new DownloadOptions();
        _gate = new SemaphoreSlim(Math.Max(1, _options.MaxConcurrentTasks), Math.Max(1, _options.MaxConcurrentTasks));
        _retry = new HttpRetryPolicy(_options.MaxTransientRetries, _options.MaxRetryAfter, _options.RetryJitterMilliseconds);

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 12,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 64
        };
        _http = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MirrorSpeed/1.2");
    }

    public DownloadTask Enqueue(
        string fileName,
        IReadOnlyList<DownloadCandidate> candidates,
        long? expectedSize,
        string? expectedSha256 = null)
    {
        if (candidates.Count == 0) throw new InvalidOperationException("没有可用的下载通道");
        var settings = _settingsProvider();
        var dir = ResolveDownloadDir(settings);
        Directory.CreateDirectory(dir);
        var path = Formats.UniquePath(dir, Formats.SanitizeFileName(fileName));
        var task = new DownloadTask
        {
            FileName = Path.GetFileName(path),
            SavePath = path,
            Candidates = candidates,
            ExpectedSize = expectedSize,
            ExpectedSha256 = Formats.NormalizeSha256(expectedSha256) ?? "",
            CurrentChannel = candidates[0].ChannelName
        };
        Tasks.Insert(0, task);
        TaskEnqueued?.Invoke(task);
        _ = RunTaskAsync(task);
        return task;
    }

    public static string ResolveDownloadDir(AppSettings settings)
    {
        return string.IsNullOrWhiteSpace(settings.DownloadDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MirrorSpeed")
            : settings.DownloadDir;
    }

    public void Cancel(DownloadTask task, bool discardArtifacts = false)
    {
        CancellationTokenSource? cts;
        lock (_ctsLock)
        {
            if (discardArtifacts) _discardOnCancel.Add(task.Id);
            _cts.TryGetValue(task.Id, out cts);
        }

        if (cts != null)
        {
            try { cts.Cancel(); } catch { /* ignore */ }
        }
        else if (discardArtifacts)
        {
            DiscardArtifacts(task);
        }
    }

    public void Resume(DownloadTask task)
    {
        if (task.Status is not (DownloadStatus.Canceled or DownloadStatus.Failed)) return;
        lock (_ctsLock)
        {
            if (_cts.ContainsKey(task.Id)) return;
        }
        _ = RunTaskAsync(task);
    }

    public void Remove(DownloadTask task)
    {
        if (task.Status is DownloadStatus.Queued or DownloadStatus.Downloading) return;
        DiscardArtifacts(task);
        Tasks.Remove(task);
    }

    public void ClearCompleted()
    {
        foreach (var t in Tasks.Where(t => t.Status == DownloadStatus.Completed).ToList())
        {
            DiscardArtifacts(t);
            Tasks.Remove(t);
        }
    }

    public void DiscardArtifacts(DownloadTask task)
    {
        TryDelete(task.PartPath);
        TryDeleteDirectory(task.PartsPath);
    }

    private async Task RunTaskAsync(DownloadTask task)
    {
        var cts = new CancellationTokenSource();
        lock (_ctsLock)
        {
            if (_cts.ContainsKey(task.Id)) return;
            _cts[task.Id] = cts;
        }

        bool acquired = false;
        try
        {
            var ct = cts.Token;
            Post(() => { task.Status = DownloadStatus.Queued; task.StatusText = "排队中"; task.Speed = 0; });
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            ct.ThrowIfCancellationRequested();
            await ExecuteAsync(task, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            bool discard;
            lock (_ctsLock) discard = _discardOnCancel.Remove(task.Id);
            if (discard) DiscardArtifacts(task);
            Post(() =>
            {
                task.Status = DownloadStatus.Canceled;
                task.StatusText = discard ? "已取消" : "已暂停";
                task.Speed = 0;
                task.VerificationState = VerificationState.Unknown;
                task.ActualSha256 = "";
            });
        }
        catch (Exception ex)
        {
            lock (_ctsLock) _discardOnCancel.Remove(task.Id);
            Post(() =>
            {
                task.Status = DownloadStatus.Failed;
                task.StatusText = "下载失败";
                task.ErrorMessage = ex.Message;
                task.Speed = 0;
            });
        }
        finally
        {
            if (acquired) _gate.Release();
            lock (_ctsLock)
            {
                _cts.Remove(task.Id);
                _discardOnCancel.Remove(task.Id);
            }
            cts.Dispose();
            Post(() => TaskFinished?.Invoke(task));
        }
    }

    private async Task ExecuteAsync(DownloadTask task, CancellationToken ct)
    {
        Exception? lastError = null;
        bool autoFallback = _settingsProvider().AutoFallback;
        var candidates = task.Candidates;

        for (int i = 0; i < candidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var cand = candidates[i];
            bool switching = i > 0;
            Post(() =>
            {
                task.CurrentChannel = cand.ChannelName;
                task.Status = DownloadStatus.Downloading;
                task.StatusText = switching ? $"切换至 {cand.ChannelName} 继续…" : "连接中…";
                task.ErrorMessage = "";
                task.VerificationState = VerificationState.Unknown;
                task.ActualSha256 = "";
            });

            try
            {
                await DownloadAttemptAsync(task, i, ct).ConfigureAwait(false);
                Post(() =>
                {
                    task.Progress = 100;
                    task.Speed = 0;
                    if (task.TotalBytes is long total) task.BytesReceived = total;
                    else if (task.ExpectedSize is long expected) task.BytesReceived = expected;
                    task.Status = DownloadStatus.Completed;
                    task.StatusText = "下载完成";
                });
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                bool canTryNext = autoFallback && i < candidates.Count - 1;
                if (!canTryNext) break;
                Post(() => { task.StatusText = "切换通道…"; task.Speed = 0; });
                await Task.Delay(300, ct).ConfigureAwait(false);
            }
        }

        var detail = lastError?.Message ?? "未知错误";
        throw new DownloadException(
            candidates.Count > 1 && autoFallback ? $"所有通道均下载失败（最后一次：{detail}）" : detail, lastError);
    }

    private async Task DownloadAttemptAsync(DownloadTask task, int candidateIndex, CancellationToken ct)
    {
        var primary = task.Candidates[candidateIndex];
        long? total = task.ExpectedSize ??
                      (primary.TotalBytes is long ctBytes && ctBytes > 0 ? ctBytes : null);

        bool canSegment = total is long totalBytes &&
                          totalBytes >= _options.SegmentThresholdBytes &&
                          primary.SupportsRange &&
                          _options.SegmentConnections > 1;
        if (canSegment)
        {
            // 分段尝试从零开始；恢复只在未取消的分段任务内复用分片状态。
            TryDelete(task.PartPath);
            ResetSinglePartState(task);
            var sources = BuildSegmentSources(task, candidateIndex, total!.Value);
            try
            {
                await DownloadSegmentedAsync(task, sources, total.Value, ct).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (RangeNotSupportedException)
            {
                TryDeleteDirectory(task.PartsPath);
                // 同一个候选回退单流；.part 已在进入分段前清空。
            }
            catch (Exception)
            {
                DiscardArtifacts(task);
                throw;
            }
        }

        await DownloadSingleAsync(task, primary, ct).ConfigureAwait(false);
    }

    // ===================== 单流下载 =====================

    private async Task DownloadSingleAsync(DownloadTask task, DownloadCandidate cand, CancellationToken ct)
    {
        var partPath = task.PartPath;
        long partLen = 0;
        try
        {
            if (File.Exists(partPath)) partLen = new FileInfo(partPath).Length;
        }
        catch
        {
            partLen = 0;
        }

        if (task.ExpectedSize is long exp0 && partLen > exp0)
        {
            TryDelete(partPath);
            partLen = 0;
            ResetSinglePartState(task);
        }
        if (partLen > 0 && !CanResumeSinglePart(task, cand))
        {
            // `.part` 必须带来源信息，或来自已验证强 ETag 相同的另一镜像；否则从头下载，
            // 避免把两个不同时间/不同版本的字节拼成“看似完整”的文件。
            TryDelete(partPath);
            partLen = 0;
            ResetSinglePartState(task);
        }
        if (task.ExpectedSize is long exp1 && exp1 > 0 && partLen == exp1)
        {
            await FinalizeSingleAsync(task, partPath, partLen, ct).ConfigureAwait(false);
            return;
        }

        using var resp = await SendWithRetryAsync(cand.Url, partLen > 0 ? partLen : null, null, ct).ConfigureAwait(false);

        if (partLen > 0 && resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            if (task.ExpectedSize is long exact && partLen == exact)
            {
                await FinalizeSingleAsync(task, partPath, partLen, ct).ConfigureAwait(false);
                return;
            }
            TryDelete(partPath);
            ResetSinglePartState(task);
            throw new DownloadException("服务器不支持断点续传 (HTTP 416)");
        }

        if (!resp.IsSuccessStatusCode)
        {
            throw StatusException((int)resp.StatusCode);
        }

        bool append = partLen > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
        long startOffset = append ? partLen : 0;
        long received = startOffset;
        long? contentLen = resp.Content.Headers.ContentLength;
        long? total = task.ExpectedSize;
        string? responseEtag = resp.Headers.ETag?.ToString();

        var contentRange = resp.Content.Headers.ContentRange;
        if (resp.StatusCode == HttpStatusCode.PartialContent &&
            (contentRange is null || contentRange.From != startOffset))
        {
            TryDelete(partPath);
            ResetSinglePartState(task);
            throw new VersionMismatchException("服务器返回的续传范围与本地断点不一致，已重新下载");
        }
        if (contentRange?.Length is long rangeLength)
        {
            long? knownTotal = task.ExpectedSize ?? cand.TotalBytes;
            if (knownTotal is long expectedTotal && rangeLength != expectedTotal)
            {
                TryDelete(partPath);
                ResetSinglePartState(task);
                throw new VersionMismatchException("远端文件大小与预期不符，已停止下载");
            }
            total = task.ExpectedSize ?? rangeLength;
        }
        else if (total is null)
        {
            if (contentLen is long len) total = startOffset + len;
            else if (cand.TotalBytes is > 0) total = cand.TotalBytes;
        }

        if (append && !string.IsNullOrEmpty(task.SinglePartETag) &&
            !string.Equals(task.SinglePartETag, responseEtag, StringComparison.Ordinal))
        {
            TryDelete(partPath);
            ResetSinglePartState(task);
            throw new VersionMismatchException("镜像文件版本已变化，已丢弃旧断点");
        }
        if (append && IsStrongETag(cand.ETag) && !string.Equals(cand.ETag, responseEtag, StringComparison.Ordinal))
        {
            TryDelete(partPath);
            ResetSinglePartState(task);
            throw new VersionMismatchException("镜像文件 ETag 与探测时不一致，已丢弃旧断点");
        }

        var mediaType = resp.Content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrEmpty(mediaType) &&
            mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
            !IsHtmlFile(task.FileName))
        {
            throw new DownloadException("通道返回了网页而不是文件（可能被限流或拦截）");
        }

        task.SinglePartSourceUrl = cand.Url;
        task.SinglePartETag = responseEtag ?? (append ? task.SinglePartETag : null);

        var tracker = new ProgressTracker();
        tracker.Report(Post, task, received, total, "下载中", true);
        var monitor = new LowSpeedMonitor(cand.ThroughputBps, _options.LowSpeedWarmup, _options.LowSpeedWindow);

        Stream stream;
        try
        {
            stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("读取响应超时");
        }

        await using (stream)
        await using (var fs = new FileStream(
                         partPath,
                         append ? FileMode.Append : FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         131072,
                         FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            var buffer = new byte[131072];
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(25));
                int n;
                try
                {
                    n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException("长时间未收到数据，连接超时");
                }
                catch (IOException ex)
                {
                    throw new DownloadException("传输中断：" + ex.Message, ex);
                }

                if (n == 0) break;

                try
                {
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                }
                catch (IOException ex)
                {
                    throw new DownloadException("写入文件失败：" + ex.Message, ex);
                }

                received += n;
                tracker.Report(Post, task, received, total, "下载中");

                long remaining = total is long t ? t - received : long.MaxValue;
                if (monitor.ShouldAbort(received - startOffset, remaining))
                    throw new LowSpeedException("下载速度持续过低，切换通道");
            }

            await fs.FlushAsync(ct).ConfigureAwait(false);

            if (contentLen.HasValue && received - startOffset != contentLen.Value)
            {
                throw new DownloadException("连接提前中断，数据不完整");
            }
        }

        await FinalizeSingleAsync(task, partPath, received, ct).ConfigureAwait(false);
    }

    private async Task FinalizeSingleAsync(DownloadTask task, string partPath, long finalLen, CancellationToken ct)
    {
        if (task.ExpectedSize is long expected && finalLen != expected)
        {
            if (finalLen > expected)
            {
                TryDelete(partPath);
                ResetSinglePartState(task);
            }
            throw new DownloadException($"下载不完整（{Formats.Bytes(finalLen)} / {Formats.Bytes(expected)}）");
        }

        Post(() =>
        {
            task.TotalBytes = task.ExpectedSize ?? task.TotalBytes ?? finalLen;
            task.BytesReceived = finalLen;
            task.Progress = 99.9;
            task.Speed = 0;
            task.StatusText = "正在校验 SHA-256…";
            task.VerificationState = VerificationState.Verifying;
        });

        string actual = await ComputeSha256Async(partPath, ct).ConfigureAwait(false);
        string expectedHash = task.ExpectedSha256;
        if (expectedHash.Length > 0 && !actual.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            Post(() =>
            {
                task.VerificationState = VerificationState.Failed;
                task.ActualSha256 = actual;
                task.StatusText = "SHA-256 校验失败";
            });
            TryDelete(partPath);
            ResetSinglePartState(task);
            throw new IntegrityException("SHA-256 校验失败（官方摘要与下载内容不一致）");
        }

        try
        {
            File.Move(partPath, task.SavePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Post(() =>
            {
                task.VerificationState = VerificationState.Unknown;
                task.StatusText = "保存文件失败";
            });
            throw new DownloadException("保存文件失败：" + ex.Message, ex);
        }

        ResetSinglePartState(task);
        Post(() =>
        {
            task.ActualSha256 = actual;
            task.VerificationState = expectedHash.Length > 0
                ? VerificationState.Verified
                : VerificationState.Unverified;
            task.Progress = 100;
            task.BytesReceived = finalLen;
            task.TotalBytes ??= finalLen;
        });
    }

    // ===================== 分段下载 =====================

    private List<DownloadCandidate> BuildSegmentSources(DownloadTask task, int candidateIndex, long total)
    {
        var primary = task.Candidates[candidateIndex];
        var sources = new List<DownloadCandidate> { primary };

        // 多源只有在强 ETag 完全一致、总大小一致时才允许混用；否则只走同一个主镜像。
        if (!IsStrongETag(primary.ETag))
            return sources;

        for (int j = candidateIndex + 1; j < task.Candidates.Count; j++)
        {
            var c = task.Candidates[j];
            if (!c.SupportsRange) continue;
            if (c.TotalBytes != total) continue;
            if (!IsStrongETag(c.ETag) ||
                !string.Equals(c.ETag, primary.ETag, StringComparison.Ordinal)) continue;
            if (sources.Any(s => string.Equals(s.Url, c.Url, StringComparison.OrdinalIgnoreCase))) continue;
            sources.Add(c);
        }
        return sources;
    }

    private async Task DownloadSegmentedAsync(
        DownloadTask task,
        IReadOnlyList<DownloadCandidate> sources,
        long total,
        CancellationToken ct)
    {
        var primary = sources[0];
        int configuredWorkers = Math.Clamp(_options.SegmentConnections, 1, 16);
        long targetChunk = Math.Max(1, total / configuredWorkers);
        long minChunk = Math.Max(1, _options.MinSegmentChunkBytes);
        long maxChunk = Math.Max(minChunk, _options.MaxSegmentChunkBytes);
        long chunkSize = Math.Min(total, Math.Clamp(targetChunk, minChunk, maxChunk));
        int chunkCount = (int)((total + chunkSize - 1) / chunkSize);
        var chunks = new List<SegmentChunk>(chunkCount);
        for (int i = 0; i < chunkCount; i++)
        {
            long start = i * chunkSize;
            long end = Math.Min(total - 1, start + chunkSize - 1);
            chunks.Add(new SegmentChunk(i, start, end));
        }

        string partsDir = task.PartsPath;
        Directory.CreateDirectory(partsDir);
        string statePath = Path.Combine(partsDir, "job.json");
        string expectedEtag = IsStrongETag(primary.ETag) ? primary.ETag! : "";

        var state = LoadSegmentState(statePath);
        bool sameSource = state is not null &&
                          string.Equals(state.SourceUrl, primary.Url, StringComparison.OrdinalIgnoreCase);
        bool sameVersion = state is not null && expectedEtag.Length > 0 &&
                           string.Equals(state.ETag, expectedEtag, StringComparison.Ordinal);
        bool compatible = state is not null &&
                          state.TotalBytes == total &&
                          state.ChunkSize == chunkSize &&
                          state.ChunkCount == chunkCount &&
                          (sameSource || sameVersion);
        if (!compatible)
        {
            TryDeleteDirectory(partsDir);
            Directory.CreateDirectory(partsDir);
            state = new SegmentJobState
            {
                TotalBytes = total,
                ChunkSize = chunkSize,
                ChunkCount = chunkCount,
                SourceUrl = primary.Url,
                ETag = expectedEtag
            };
        }

        var completed = new HashSet<int>();
        foreach (int index in state!.Completed)
        {
            if (index < 0 || index >= chunks.Count) continue;
            string path = ChunkBinPath(partsDir, index);
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length == chunks[index].Length)
                    completed.Add(index);
            }
            catch { /* ignore damaged chunk */ }
        }
        state.Completed = completed.OrderBy(x => x).ToList();
        SaveSegmentState(statePath, state);

        long completedBytes = completed.Sum(i => chunks[i].Length);
        int workerCount = Math.Min(configuredWorkers, Math.Max(1, chunkCount - completed.Count));
        string channelText = sources.Count > 1
            ? $"{primary.ChannelName} 等 {sources.Count} 个同版本源 · {workerCount} 段"
            : $"{primary.ChannelName} · {workerCount} 段";
        string runningText = $"{workerCount} 段下载中";

        Post(() =>
        {
            task.CurrentChannel = channelText;
            task.TotalBytes = total;
            task.BytesReceived = completedBytes;
            task.Progress = total > 0 ? Math.Min(99.9, completedBytes * 100.0 / total) : 0;
            task.Status = DownloadStatus.Downloading;
            task.StatusText = completed.Count > 0 ? $"{runningText}（继续上次分片）" : runningText;
            task.Speed = 0;
            task.VerificationState = VerificationState.Unknown;
            task.ActualSha256 = "";
        });

        var remaining = chunks.Where(c => !completed.Contains(c.Index)).ToList();
        if (remaining.Count > 0)
        {
            var slots = BuildWorkerSlots(sources, workerCount);
            var queue = new ConcurrentQueue<SegmentChunk>(remaining);
            var tracker = new ProgressTracker();
            long received = completedBytes;
            var stateLock = new object();
            Exception? failure = null;
            using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = jobCts.Token;
            Action<long> onDelta = delta =>
            {
                long now = Interlocked.Add(ref received, delta);
                tracker.Report(Post, task, now, total, runningText);
            };
            tracker.Report(Post, task, received, total, runningText, true);

            var workerTasks = new List<Task>(workerCount);
            for (int w = 0; w < workerCount; w++)
            {
                workerTasks.Add(Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (!queue.TryDequeue(out var chunk)) return;
                        try
                        {
                            await DownloadChunkAsync(task, chunk, slots, expectedEtag, total, partsDir, token, onDelta)
                                .ConfigureAwait(false);
                            lock (stateLock)
                            {
                                if (!state.Completed.Contains(chunk.Index))
                                {
                                    state.Completed.Add(chunk.Index);
                                    state.Completed.Sort();
                                    SaveSegmentState(statePath, state);
                                }
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            return;
                        }
                        catch (Exception ex)
                        {
                            Interlocked.CompareExchange(ref failure, ex, null);
                            try { jobCts.Cancel(); } catch { /* ignore */ }
                            return;
                        }
                    }
                }));
            }

            await Task.WhenAll(workerTasks).ConfigureAwait(false);
            if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
            if (failure is not null) throw failure;
        }

        int doneCount = state.Completed.Count;
        if (doneCount != chunkCount || chunks.Any(c => !state.Completed.Contains(c.Index)))
            throw new DownloadException("分段下载未全部完成");

        Post(() =>
        {
            task.TotalBytes = total;
            task.BytesReceived = total;
            task.Progress = 99.9;
            task.Speed = 0;
            task.StatusText = "正在合并并校验 SHA-256…";
            task.VerificationState = VerificationState.Verifying;
        });

        string mergedTmp = Path.Combine(partsDir, "merged.tmp");
        string actual;
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(
                             mergedTmp, FileMode.Create, FileAccess.Write, FileShare.None,
                             262144, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[262144];
                foreach (var chunk in chunks)
                {
                    await using var input = new FileStream(
                        ChunkBinPath(partsDir, chunk.Index), FileMode.Open, FileAccess.Read, FileShare.Read,
                        131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    while (true)
                    {
                        int n = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        hasher.AppendData(buffer, 0, n);
                        await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    }
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            actual = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(mergedTmp);
            throw;
        }
        catch
        {
            TryDelete(mergedTmp);
            throw;
        }

        string expectedHash = task.ExpectedSha256;
        if (expectedHash.Length > 0 && !actual.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            Post(() =>
            {
                task.VerificationState = VerificationState.Failed;
                task.ActualSha256 = actual;
                task.StatusText = "SHA-256 校验失败";
            });
            TryDelete(mergedTmp);
            DiscardArtifacts(task);
            throw new IntegrityException("SHA-256 校验失败（官方摘要与下载内容不一致）");
        }

        try
        {
            File.Move(mergedTmp, task.SavePath, overwrite: true);
        }
        catch (Exception ex)
        {
            throw new DownloadException("保存文件失败：" + ex.Message, ex);
        }

        TryDeleteDirectory(partsDir);
        Post(() =>
        {
            task.TotalBytes = total;
            task.BytesReceived = total;
            task.ActualSha256 = actual;
            task.VerificationState = expectedHash.Length > 0
                ? VerificationState.Verified
                : VerificationState.Unverified;
            task.Progress = 100;
        });
    }

    private async Task DownloadChunkAsync(
        DownloadTask task,
        SegmentChunk chunk,
        IReadOnlyList<DownloadCandidate> slots,
        string expectedEtag,
        long total,
        string partsDir,
        CancellationToken ct,
        Action<long> onDelta)
    {
        string binPath = ChunkBinPath(partsDir, chunk.Index);
        string tmpPath = binPath + ".tmp";
        int attempts = Math.Max(1, _options.SegmentChunkAttempts);
        Exception? lastError = null;

        for (int attempt = 0; attempt < attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var source = slots[(chunk.Index + attempt) % slots.Count];
            long attemptBytes = 0;
            try
            {
                TryDelete(tmpPath);
                using var resp = await SendWithRetryAsync(source.Url, chunk.Start, chunk.End, ct).ConfigureAwait(false);

                if (resp.StatusCode == HttpStatusCode.OK)
                    throw new RangeNotSupportedException("镜像忽略了 Range 请求");
                if (!resp.IsSuccessStatusCode)
                    throw StatusException((int)resp.StatusCode);
                if (resp.StatusCode != HttpStatusCode.PartialContent)
                    throw new DownloadException($"分段请求返回 HTTP {(int)resp.StatusCode}");

                var contentRange = resp.Content.Headers.ContentRange;
                if (contentRange is null ||
                    contentRange.From != chunk.Start ||
                    contentRange.To != chunk.End ||
                    contentRange.Length != total)
                {
                    throw new VersionMismatchException("镜像返回的分段范围与预期不一致");
                }

                var mediaType = resp.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrEmpty(mediaType) &&
                    mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                    !IsHtmlFile(task.FileName))
                {
                    throw new DownloadException("镜像返回了网页而不是文件（可能被限流或拦截）");
                }

                string? responseEtag = resp.Headers.ETag?.ToString();
                if (!string.IsNullOrEmpty(expectedEtag) &&
                    !string.Equals(expectedEtag, responseEtag, StringComparison.Ordinal))
                {
                    throw new VersionMismatchException("镜像文件版本与探测时不一致");
                }

                if (resp.Content.Headers.ContentLength is long contentLength && contentLength != chunk.Length)
                    throw new DownloadException($"分段长度与预期不一致（{contentLength} / {chunk.Length}）");

                var monitor = new LowSpeedMonitor(source.ThroughputBps, _options.LowSpeedWarmup, _options.LowSpeedWindow);
                try
                {
                    await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var fs = new FileStream(
                        tmpPath, FileMode.Create, FileAccess.Write, FileShare.None,
                        131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    var buffer = new byte[131072];
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        readCts.CancelAfter(TimeSpan.FromSeconds(25));
                        int n;
                        try
                        {
                            n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            throw new TimeoutException("长时间未收到数据，连接超时");
                        }
                        catch (IOException ex)
                        {
                            throw new DownloadException("传输中断：" + ex.Message, ex);
                        }

                        if (n == 0) break;

                        await fs.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                        attemptBytes += n;
                        onDelta(n);
                        if (monitor.ShouldAbort(attemptBytes, chunk.Length - attemptBytes))
                            throw new LowSpeedException("分段下载速度持续过低");
                    }
                    await fs.FlushAsync(ct).ConfigureAwait(false);
                }
                catch (IOException ex)
                {
                    throw new DownloadException("分段写入/读取失败：" + ex.Message, ex);
                }

                if (attemptBytes != chunk.Length)
                    throw new DownloadException($"分段数据不完整（{attemptBytes} / {chunk.Length}）");

                File.Move(tmpPath, binPath, overwrite: true);
                return;
            }
            catch (OperationCanceledException)
            {
                if (attemptBytes > 0) onDelta(-attemptBytes);
                TryDelete(tmpPath);
                throw;
            }
            catch (Exception ex) when (
                ex is LowSpeedException or DownloadException or IOException or HttpRequestException or TimeoutException)
            {
                if (attemptBytes > 0) onDelta(-attemptBytes);
                TryDelete(tmpPath);
                lastError = ex;
                bool fatal = ex is RangeNotSupportedException or VersionMismatchException;
                if (fatal || attempt == attempts - 1) throw;
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }

        throw lastError ?? new DownloadException("分段下载失败");
    }

    private static List<DownloadCandidate> BuildWorkerSlots(IReadOnlyList<DownloadCandidate> sources, int count)
    {
        var pool = sources.OrderByDescending(s => s.ThroughputBps).ToList();
        if (pool.Count == 1)
            return Enumerable.Repeat(pool[0], count).ToList();

        double totalWeight = pool.Sum(s => Math.Max(1, s.ThroughputBps));
        var slots = new List<DownloadCandidate>(count);
        double cumulative = 0;
        int index = 0;
        double currentWeight = Math.Max(1, pool[0].ThroughputBps);
        for (int i = 0; i < count; i++)
        {
            double target = (i + 0.5) * totalWeight / count;
            while (index < pool.Count - 1 && target > cumulative + currentWeight)
            {
                cumulative += currentWeight;
                index++;
                currentWeight = Math.Max(1, pool[index].ThroughputBps);
            }
            slots.Add(pool[index]);
        }
        return slots;
    }

    private sealed class SegmentChunk
    {
        public int Index { get; }
        public long Start { get; }
        public long End { get; }
        public long Length => End - Start + 1;

        public SegmentChunk(int index, long start, long end)
        {
            Index = index;
            Start = start;
            End = end;
        }
    }

    private sealed class SegmentJobState
    {
        public int SchemaVersion { get; set; } = 1;
        public long TotalBytes { get; set; }
        public long ChunkSize { get; set; }
        public int ChunkCount { get; set; }
        public string SourceUrl { get; set; } = "";
        public string ETag { get; set; } = "";
        public List<int> Completed { get; set; } = new();
    }

    private static string ChunkBinPath(string partsDir, int index) =>
        Path.Combine(partsDir, $"chunk-{index:D5}.bin");

    private static SegmentJobState? LoadSegmentState(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var state = JsonSerializer.Deserialize<SegmentJobState>(
                File.ReadAllText(path), SettingsService.JsonOpts);
            if (state is null) return null;
            state.Completed ??= new List<int>();
            return state;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveSegmentState(string path, SegmentJobState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, SettingsService.JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // 状态文件写失败不终止已下载分片；重新启动时会按实际分片长度校验。
        }
    }

    // ===================== 网络请求 / 通用辅助 =====================

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        string url, long? rangeFrom, long? rangeTo, CancellationToken ct)
    {
        return await _retry.SendAsync(async token =>
        {
            using var req = CreateGetRequest(url, rangeFrom, rangeTo);
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage CreateGetRequest(string url, long? rangeFrom, long? rangeTo)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (rangeFrom is long from)
            req.Headers.Range = new RangeHeaderValue(from, rangeTo);
        return req;
    }

    private static DownloadException StatusException(int code) => new(code switch
    {
        403 => "通道拒绝访问 (HTTP 403)",
        404 => "文件不存在或尚未同步 (HTTP 404)",
        416 => "服务器不支持断点续传 (HTTP 416)",
        429 => "通道触发限流 (HTTP 429)",
        500 or 502 or 503 or 504 => $"通道暂时不可用 (HTTP {code})",
        _ => $"通道返回 HTTP {code}"
    });

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool IsHtmlFile(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext is ".html" or ".htm" or ".xhtml";
    }

    private static bool IsStrongETag(string? etag) =>
        !string.IsNullOrWhiteSpace(etag) &&
        !etag.StartsWith("W/", StringComparison.OrdinalIgnoreCase);

    private static void ResetSinglePartState(DownloadTask task)
    {
        task.SinglePartSourceUrl = "";
        task.SinglePartETag = null;
    }

    private static bool CanResumeSinglePart(DownloadTask task, DownloadCandidate candidate)
    {
        if (string.IsNullOrEmpty(task.SinglePartSourceUrl)) return false;
        if (string.Equals(task.SinglePartSourceUrl, candidate.Url, StringComparison.OrdinalIgnoreCase))
            return true;
        return IsStrongETag(task.SinglePartETag) &&
               IsStrongETag(candidate.ETag) &&
               string.Equals(task.SinglePartETag, candidate.ETag, StringComparison.Ordinal);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignore
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // ignore
        }
    }

    private static void Post(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    private sealed class ProgressTracker
    {
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly object _lock = new();
        private long _lastMs;
        private long _lastBytes;
        private double _ema;

        public void Report(
            Action<Action> post, DownloadTask task, long received, long? total,
            string statusText, bool force = false)
        {
            long now = _sw.ElapsedMilliseconds;
            lock (_lock)
            {
                if (!force && now - _lastMs < 120) return;
                double dt = (_lastMs == 0 ? now : now - _lastMs) / 1000.0;
                double inst = dt > 0 ? (received - _lastBytes) / dt : 0;
                _ema = _lastMs == 0
                    ? Math.Max(0, inst)
                    : (_ema <= 0 ? Math.Max(0, inst) : _ema * 0.6 + Math.Max(0, inst) * 0.4);
                _lastMs = now;
                _lastBytes = received;

                long snapReceived = received;
                long? snapTotal = total;
                double snapSpeed = _ema;
                post(() =>
                {
                    if (task.Status != DownloadStatus.Downloading) return;
                    task.TotalBytes = snapTotal;
                    task.BytesReceived = snapReceived;
                    task.Speed = snapSpeed;
                    task.StatusText = statusText;
                    if (snapTotal is > 0)
                        task.Progress = Math.Min(99.9, snapReceived * 100.0 / snapTotal.Value);
                });
            }
        }
    }

    private sealed class LowSpeedMonitor
    {
        private readonly double _thresholdBps;
        private readonly double _warmupMs;
        private readonly double _windowMs;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private long _lastMs;
        private long _lastBytes;
        private double _lowMs;

        public LowSpeedMonitor(double probedThroughputBps, TimeSpan warmup, TimeSpan window)
        {
            _thresholdBps = probedThroughputBps > 0 ? probedThroughputBps * 0.25 : 0;
            _warmupMs = Math.Max(0, warmup.TotalMilliseconds);
            _windowMs = Math.Max(100, window.TotalMilliseconds);
        }

        public bool ShouldAbort(long attemptBytes, long remainingBytes)
        {
            if (_thresholdBps <= 0 || remainingBytes <= 128 * 1024) return false;
            long now = _sw.ElapsedMilliseconds;
            if (now < _warmupMs)
            {
                _lastMs = now;
                _lastBytes = attemptBytes;
                return false;
            }

            long dt = now - _lastMs;
            if (dt < 500) return false;
            long db = attemptBytes - _lastBytes;
            double bps = db * 1000.0 / dt;
            _lastMs = now;
            _lastBytes = attemptBytes;
            if (bps < _thresholdBps) _lowMs += dt;
            else _lowMs = 0;
            return _lowMs >= _windowMs;
        }
    }
}
