using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
using MirrorSpeed.Models;
using MirrorSpeed.ViewModels;

namespace MirrorSpeed.Services;

/// <summary>
/// 内置下载器：最多同时 2 个任务；支持断点续传（.part 文件 + Range）、
/// 通道失败自动切换（切换后从断点继续），并实时上报进度与速度。
/// </summary>
public sealed class DownloadManager
{
    private readonly Func<AppSettings> _settingsProvider;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(2, 2);
    private readonly object _ctsLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _cts = new();

    public ObservableCollection<DownloadTask> Tasks { get; } = new();

    public event Action<DownloadTask>? TaskEnqueued;
    public event Action<DownloadTask>? TaskFinished;

    public DownloadManager(Func<AppSettings> settingsProvider)
    {
        _settingsProvider = settingsProvider;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 12,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MirrorSpeed/1.0");
    }

    public DownloadTask Enqueue(string fileName, IReadOnlyList<DownloadCandidate> candidates, long? expectedSize)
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

    public void Cancel(DownloadTask task)
    {
        CancellationTokenSource? cts;
        lock (_ctsLock) _cts.TryGetValue(task.Id, out cts);
        try { cts?.Cancel(); } catch { /* ignore */ }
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
        if (task.Status != DownloadStatus.Completed) TryDelete(task.PartPath);
        Tasks.Remove(task);
    }

    public void ClearCompleted()
    {
        foreach (var t in Tasks.Where(t => t.Status == DownloadStatus.Completed).ToList())
            Tasks.Remove(t);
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
            Post(() => { task.Status = DownloadStatus.Canceled; task.StatusText = "已暂停"; task.Speed = 0; });
        }
        catch (Exception ex)
        {
            Post(() => { task.Status = DownloadStatus.Failed; task.StatusText = "下载失败"; task.ErrorMessage = ex.Message; task.Speed = 0; });
        }
        finally
        {
            if (acquired) _gate.Release();
            lock (_ctsLock) _cts.Remove(task.Id);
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
            });

            try
            {
                await DownloadFromCandidateAsync(task, cand, ct).ConfigureAwait(false);
                Post(() =>
                {
                    task.Progress = 100;
                    task.Speed = 0;
                    if (task.TotalBytes is long total) task.BytesReceived = total;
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

    private async Task DownloadFromCandidateAsync(DownloadTask task, DownloadCandidate cand, CancellationToken ct)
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
        }
        if (task.ExpectedSize is long exp1 && exp1 > 0 && partLen == exp1)
        {
            File.Move(partPath, task.SavePath, overwrite: true);
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(20));
        using var req = new HttpRequestMessage(HttpMethod.Get, cand.Url);
        req.Headers.TryAddWithoutValidation("Accept", "*/*");
        if (partLen > 0) req.Headers.Range = new RangeHeaderValue(partLen, null);

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("连接超时");
        }
        catch (HttpRequestException ex)
        {
            throw new DownloadException("连接失败：" + ex.Message, ex);
        }

        using (resp)
        {
            if (partLen > 0 && resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                if (task.ExpectedSize is long exp2 && partLen != exp2)
                {
                    TryDelete(partPath);
                    throw new DownloadException("服务器不支持断点续传 (HTTP 416)");
                }
                File.Move(partPath, task.SavePath, overwrite: true);
                return;
            }

            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                string msg = code switch
                {
                    403 => "通道拒绝访问 (HTTP 403)",
                    404 => "文件不存在或尚未同步 (HTTP 404)",
                    429 => "通道触发限流 (HTTP 429)",
                    500 or 502 or 503 or 504 => $"通道暂时不可用 (HTTP {code})",
                    _ => $"通道返回 HTTP {code}"
                };
                throw new DownloadException(msg);
            }

            bool append = partLen > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
            long startOffset = append ? partLen : 0;
            long received = startOffset;
            long? contentLen = resp.Content.Headers.ContentLength;
            long? total = task.ExpectedSize ?? (contentLen.HasValue ? startOffset + contentLen.Value : null);

            var mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrEmpty(mediaType) &&
                mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                !IsHtmlFile(task.FileName))
            {
                throw new DownloadException("通道返回了网页而不是文件（可能被限流或拦截）");
            }

            Stream stream;
            try
            {
                stream = await resp.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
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
                Post(() =>
                {
                    task.TotalBytes = total;
                    task.BytesReceived = received;
                    task.Speed = 0;
                    if (total is > 0) task.Progress = Math.Min(99.0, received * 100.0 / total.Value);
                    else task.Progress = 0;
                });

                var buffer = new byte[131072];
                var sw = Stopwatch.StartNew();
                long sampleBytes = received;
                long lastUiMs = 0;
                double speed = 0;

                while (true)
                {
                    linked.CancelAfter(TimeSpan.FromSeconds(25));
                    int n;
                    try
                    {
                        n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), linked.Token).ConfigureAwait(false);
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
                    long now = sw.ElapsedMilliseconds;
                    if (now - lastUiMs >= 120)
                    {
                        double dt = (now - lastUiMs) / 1000.0;
                        double inst = dt > 0 ? (received - sampleBytes) / dt : 0;
                        speed = speed <= 0 ? inst : speed * 0.6 + inst * 0.4;
                        sampleBytes = received;
                        lastUiMs = now;

                        long snapReceived = received;
                        double snapSpeed = speed;
                        Post(() =>
                        {
                            task.TotalBytes = total;
                            task.BytesReceived = snapReceived;
                            if (total is > 0) task.Progress = Math.Min(99.9, snapReceived * 100.0 / total.Value);
                            task.Speed = snapSpeed;
                            task.StatusText = "下载中";
                        });
                    }
                }

                await fs.FlushAsync(ct).ConfigureAwait(false);

                if (contentLen.HasValue && received - startOffset != contentLen.Value)
                {
                    throw new DownloadException("连接提前中断，数据不完整");
                }
            }
        }

        long finalLen;
        try
        {
            finalLen = new FileInfo(partPath).Length;
        }
        catch
        {
            throw new DownloadException("临时文件丢失");
        }

        if (task.ExpectedSize is long expected && finalLen != expected)
        {
            if (finalLen > expected)
            {
                TryDelete(partPath);
                throw new DownloadException("文件大小与预期不一致，已丢弃异常数据");
            }
            // 保留 .part，下一条通道可从断点续传
            throw new DownloadException($"下载不完整（{Formats.Bytes(finalLen)} / {Formats.Bytes(expected)}）");
        }

        try
        {
            File.Move(partPath, task.SavePath, overwrite: true);
        }
        catch (Exception ex)
        {
            throw new DownloadException("保存文件失败：" + ex.Message, ex);
        }
    }

    private static bool IsHtmlFile(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext is ".html" or ".htm" or ".xhtml";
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

    private static void Post(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
