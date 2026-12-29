using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

/// <summary>
/// 对一个下载通道做真实样本探测：读取最多 256KB，记录首字节耗时、预热后的稳定吞吐、
/// Range 支持、总大小与 ETag，并拒绝明显不是目标文件的 HTML 错误页。
/// </summary>
public sealed class ChannelProbeService : IDisposable
{
    public const int DefaultSampleBytes = 256 * 1024;
    private const int WarmupBytes = 64 * 1024;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2.5);

    private readonly HttpClient _http;

    public ChannelProbeService()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            MaxConnectionsPerServer = 32
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MirrorSpeed/1.2");
    }

    public async Task<ProbeResult> CheckAsync(
        string url,
        CancellationToken ct = default,
        int sampleBytes = DefaultSampleBytes)
    {
        sampleBytes = Math.Max(64 * 1024, Math.Min(sampleBytes, 1024 * 1024));
        var sw = Stopwatch.StartNew();
        long ttfbMs = 0;
        int statusCode = 0;
        string? contentType = null;
        string? etag = null;
        bool supportsRange = false;
        long? totalBytes = null;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return Fail(ProbeFailureKind.Network, "地址无效");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(ProbeTimeout);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Range = new RangeHeaderValue(0, sampleBytes - 1);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            req.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            ttfbMs = sw.ElapsedMilliseconds;
            statusCode = (int)resp.StatusCode;
            contentType = resp.Content.Headers.ContentType?.MediaType;
            etag = resp.Headers.ETag?.ToString();

            if (!resp.IsSuccessStatusCode)
            {
                string msg = statusCode switch
                {
                    403 => "拒绝访问 (HTTP 403)",
                    404 => "文件不存在或尚未同步 (HTTP 404)",
                    416 => "Range 请求被拒绝 (HTTP 416)",
                    429 => "通道限流 (HTTP 429)",
                    500 or 502 or 503 or 504 => $"通道暂时不可用 (HTTP {statusCode})",
                    _ => $"通道返回 HTTP {statusCode}"
                };
                return Fail(ProbeFailureKind.Http, msg, statusCode, ttfbMs, contentType, etag);
            }

            if (!LooksLikeHtmlUrl(uri) &&
                !string.IsNullOrEmpty(contentType) &&
                contentType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                return Fail(ProbeFailureKind.Html,
                    "通道返回了网页而不是文件（可能被限流或拦截）",
                    statusCode, ttfbMs, contentType, etag);
            }

            var contentRange = resp.Content.Headers.ContentRange;
            var contentLength = resp.Content.Headers.ContentLength;
            if (contentRange?.Length is long rangeLength) totalBytes = rangeLength;
            else if (resp.StatusCode == HttpStatusCode.OK && contentLength is long fullLength) totalBytes = fullLength;
            supportsRange = resp.StatusCode == HttpStatusCode.PartialContent && contentRange is not null;

            long bytesRead = 0;
            double? warmupSeconds = null;
            long bytesAtWarmup = 0;
            bool readTimedOut = false;
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            try
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
                while (bytesRead < sampleBytes)
                {
                    int want = (int)Math.Min(buffer.Length, sampleBytes - bytesRead);
                    int n = await stream.ReadAsync(buffer.AsMemory(0, want), linked.Token).ConfigureAwait(false);
                    if (n <= 0) break;
                    bytesRead += n;
                    if (warmupSeconds is null && bytesRead >= WarmupBytes)
                    {
                        warmupSeconds = sw.Elapsed.TotalSeconds;
                        bytesAtWarmup = bytesRead;
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 慢通道在 2.5 秒内没读满样本，仍保留已读到的数据。仅当完全没收到正文时才判超时失败；
                // 读到的字节数已足够给出一个保守的吞吐下界，避免慢但可用的镜像被误判为不可用。
                readTimedOut = true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if (bytesRead == 0)
                return readTimedOut
                    ? Fail(ProbeFailureKind.Timeout, "测速超时（2.5 秒内未收到正文）",
                        statusCode, ttfbMs, contentType, etag)
                    : Fail(ProbeFailureKind.InvalidResponse, "通道返回空内容",
                        statusCode, ttfbMs, contentType, etag);

            if (!readTimedOut && contentLength is long expectedLength)
            {
                long expectedRead = Math.Min(sampleBytes, expectedLength);
                if (bytesRead < expectedRead)
                {
                    return Fail(ProbeFailureKind.InvalidResponse,
                        $"响应不完整（仅收到 {bytesRead} / {expectedRead} 字节）",
                        statusCode, ttfbMs, contentType, etag);
                }
            }

            double elapsed = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
            double speed;
            if (warmupSeconds is double warm && bytesRead > bytesAtWarmup)
            {
                double steadySeconds = Math.Max(elapsed - warm, 0.001);
                speed = (bytesRead - bytesAtWarmup) / steadySeconds;
            }
            else
            {
                speed = bytesRead / elapsed;
            }

            return new ProbeResult(
                true, statusCode, Math.Max(1, ttfbMs), speed, bytesRead,
                supportsRange, totalBytes, contentType, etag, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail(ProbeFailureKind.Timeout, "测速超时（2.5 秒内未收到响应头）",
                statusCode, ttfbMs, contentType, etag);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return Fail(ProbeFailureKind.Network, "连接失败：" + ex.Message,
                statusCode, ttfbMs, contentType, etag);
        }
        catch (Exception ex)
        {
            return Fail(ProbeFailureKind.Network, ex.Message,
                statusCode, ttfbMs, contentType, etag);
        }

        ProbeResult Fail(
            ProbeFailureKind kind, string error,
            int code = 0, long ttfb = 0, string? ctValue = null, string? etagValue = null)
            => new(false, code, ttfb, 0, 0, false, null, ctValue, etagValue, error, kind);
    }

    public static bool LooksLikeHtmlUrl(Uri uri)
    {
        var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        return ext is ".html" or ".htm" or ".xhtml";
    }

    public void Dispose() => _http.Dispose();
}
