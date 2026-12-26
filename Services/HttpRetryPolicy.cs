using System.Net.Http;

namespace MirrorSpeed.Services;

/// <summary>对限流/暂时性错误执行有限重试，尊重 Retry-After，并保持取消可控。</summary>
public sealed class HttpRetryPolicy
{
    public int MaxRetries { get; }
    public TimeSpan MaxRetryAfter { get; }
    public int JitterMilliseconds { get; }

    public HttpRetryPolicy(int maxRetries, TimeSpan maxRetryAfter, int jitterMilliseconds)
    {
        MaxRetries = Math.Max(0, maxRetries);
        MaxRetryAfter = maxRetryAfter < TimeSpan.Zero ? TimeSpan.Zero : maxRetryAfter;
        JitterMilliseconds = Math.Max(0, jitterMilliseconds);
    }

    public static bool IsTransientStatusCode(int statusCode) =>
        statusCode is 408 or 429 or 500 or 502 or 503 or 504;

    public TimeSpan GetDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is TimeSpan delta)
            return Clamp(delta);
        if (retryAfter?.Date is DateTimeOffset date)
            return Clamp(date - DateTimeOffset.UtcNow);

        double ms = Math.Min(8000, 500 * Math.Pow(2, Math.Max(0, attempt)));
        if (JitterMilliseconds > 0)
            ms += Random.Shared.Next(0, JitterMilliseconds + 1);
        return TimeSpan.FromMilliseconds(ms);
    }

    /// <summary>发送请求；若返回 408/429/5xx 且仍有重试额度，等待后重试，最终返回最后一次响应。</summary>
    public async Task<HttpResponseMessage> SendAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var response = await send(ct).ConfigureAwait(false);
            if (attempt >= MaxRetries || !IsTransientStatusCode((int)response.StatusCode))
                return response;

            TimeSpan delay = GetDelay(response, attempt);
            response.Dispose();
            await Task.Delay(delay, ct).ConfigureAwait(false);
        }
    }

    private TimeSpan Clamp(TimeSpan delay)
    {
        if (delay < TimeSpan.Zero) return TimeSpan.Zero;
        return delay > MaxRetryAfter ? MaxRetryAfter : delay;
    }
}
