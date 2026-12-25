using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace MirrorSpeed.Services;

public sealed record HealthResult(bool Ok, int StatusCode, long ElapsedMs, string? Error);

/// <summary>通过发送极小 Range 请求检测某个通道是否可用，并测量到响应头的耗时。</summary>
public sealed class HealthCheckService
{
    private readonly HttpClient _http;

    public HealthCheckService()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3)
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MirrorSpeed/1.0");
    }

    public async Task<HealthResult> CheckAsync(string url, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            sw.Stop();
            int code = (int)resp.StatusCode;
            if (resp.IsSuccessStatusCode)
                return new HealthResult(true, code, sw.ElapsedMilliseconds, null);
            return new HealthResult(false, code, sw.ElapsedMilliseconds, $"HTTP {code}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new HealthResult(false, 0, sw.ElapsedMilliseconds, "超时");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new HealthResult(false, 0, sw.ElapsedMilliseconds, ex is HttpRequestException ? "连接失败" : ex.Message);
        }
    }
}
