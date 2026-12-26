using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MirrorSpeed.Tests;

internal sealed record MockRequest(
    string Method,
    string Target,
    IReadOnlyDictionary<string, string> Headers,
    long? RangeFrom,
    long? RangeTo)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

internal sealed class MockResponse
{
    public int StatusCode { get; init; } = 200;
    public byte[] Body { get; init; } = Array.Empty<byte>();
    public string ContentType { get; init; } = "application/octet-stream";
    public string? ETag { get; init; }
    public bool SupportsRange { get; init; } = true;
    public int DelayBeforeHeadersMs { get; init; }
    public int DelayPerChunkMs { get; init; }
    public int WriteChunkBytes { get; init; } = 16 * 1024;
    /// <summary>声明完整 Content-Length，但只发送这么多正文，用于模拟连接中断。</summary>
    public int? TruncateAfterBytes { get; init; }
    public string? RetryAfter { get; init; }

    public static MockResponse Json(object value) => new()
    {
        Body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)),
        ContentType = "application/json"
    };

    public static MockResponse Text(string text, string contentType = "text/plain; charset=utf-8") => new()
    {
        Body = Encoding.UTF8.GetBytes(text),
        ContentType = contentType
    };

    public static MockResponse Status(int statusCode, string? retryAfter = null) => new()
    {
        StatusCode = statusCode,
        RetryAfter = retryAfter
    };
}

/// <summary>本地环回 HTTP/1.1 测试服务器：零额外 NuGet 依赖，不访问公网。</summary>
internal sealed class MockHttpServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<MockRequest, MockResponse> _handler;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly List<Task> _handlerTasks = new();
    private readonly object _taskLock = new();
    private readonly ConcurrentQueue<MockRequest> _requests = new();
    private int _activeHandlers;
    private int _maxConcurrentHandlers;
    private int _requestCount;
    private bool _disposed;

    public string BaseUrl { get; }
    public IReadOnlyCollection<MockRequest> Requests => _requests.ToArray();
    public int RequestCount => Volatile.Read(ref _requestCount);
    public int MaxConcurrentHandlers => Volatile.Read(ref _maxConcurrentHandlers);
    public Exception? HandlerError { get; private set; }

    public MockHttpServer(Func<MockRequest, MockResponse> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        BaseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _acceptLoop = AcceptLoopAsync();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            var task = HandleClientAsync(client);
            lock (_taskLock) _handlerTasks.Add(task);
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        Interlocked.Increment(ref _activeHandlers);
        int active = Volatile.Read(ref _activeHandlers);
        UpdateMax(active);

        using (client)
        {
            try
            {
                client.NoDelay = true;
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false,
                    bufferSize: 8192, leaveOpen: true);

                string? requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine)) return;
                string[] parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return;

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (true)
                {
                    string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (string.IsNullOrEmpty(line)) break;
                    int colon = line.IndexOf(':');
                    if (colon > 0)
                        headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                }

                var (rangeFrom, rangeTo) = ParseRange(headers.TryGetValue("Range", out var range) ? range : null);
                var request = new MockRequest(parts[0], parts[1], headers, rangeFrom, rangeTo);
                _requests.Enqueue(request);
                Interlocked.Increment(ref _requestCount);

                MockResponse response;
                try
                {
                    response = _handler(request);
                }
                catch (Exception ex)
                {
                    HandlerError ??= ex;
                    response = MockResponse.Status(500);
                }

                if (response.DelayBeforeHeadersMs > 0)
                    await Task.Delay(response.DelayBeforeHeadersMs, _cts.Token).ConfigureAwait(false);

                await WriteResponseAsync(stream, request, response, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 测试结束或客户端主动取消。
            }
            catch (IOException)
            {
                // 客户端取消后会关闭连接。
            }
            finally
            {
                Interlocked.Decrement(ref _activeHandlers);
            }
        }
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream, MockRequest request, MockResponse response, CancellationToken ct)
    {
        byte[] payload;
        bool partial = false;
        long from = 0, to = 0, total = response.Body.LongLength;

        if (response.StatusCode == 200 && request.Method == "GET" &&
            response.SupportsRange && request.RangeFrom is long requestedFrom)
        {
            from = requestedFrom;
            to = Math.Min(request.RangeTo ?? (total - 1), total - 1);
            if (from >= total || to < from)
            {
                string headers416 = $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{total}\r\n" +
                                    "Content-Length: 0\r\nConnection: close\r\n\r\n";
                byte[] bytes416 = Encoding.ASCII.GetBytes(headers416);
                await stream.WriteAsync(bytes416, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                return;
            }
            partial = true;
            payload = response.Body.AsSpan((int)from, (int)(to - from + 1)).ToArray();
        }
        else
        {
            payload = response.Body;
        }

        int statusCode = partial ? 206 : response.StatusCode;
        string reason = statusCode switch
        {
            200 => "OK",
            206 => "Partial Content",
            400 => "Bad Request",
            404 => "Not Found",
            416 => "Range Not Satisfiable",
            429 => "Too Many Requests",
            500 => "Internal Server Error",
            503 => "Service Unavailable",
            _ => "Status"
        };

        var head = new StringBuilder();
        head.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {statusCode} {reason}\r\n");
        head.Append(CultureInfo.InvariantCulture, $"Content-Type: {response.ContentType}\r\n");
        head.Append(CultureInfo.InvariantCulture, $"Content-Length: {payload.Length}\r\n");
        head.Append("Accept-Ranges: bytes\r\n");
        head.Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(response.ETag))
            head.Append(CultureInfo.InvariantCulture, $"ETag: {response.ETag}\r\n");
        if (partial)
        {
            head.Append(CultureInfo.InvariantCulture, $"Content-Range: bytes {from}-{to}/{total}\r\n");
        }
        if (!string.IsNullOrEmpty(response.RetryAfter))
            head.Append(CultureInfo.InvariantCulture, $"Retry-After: {response.RetryAfter}\r\n");
        head.Append("\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(head.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);

        if (request.Method != "HEAD")
        {
            int toWrite = response.TruncateAfterBytes is int max ? Math.Min(max, payload.Length) : payload.Length;
            int chunkSize = Math.Max(1, response.WriteChunkBytes);
            for (int offset = 0; offset < toWrite; offset += chunkSize)
            {
                int count = Math.Min(chunkSize, toWrite - offset);
                await stream.WriteAsync(payload.AsMemory(offset, count), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                if (response.DelayPerChunkMs > 0 && offset + count < toWrite)
                    await Task.Delay(response.DelayPerChunkMs, ct).ConfigureAwait(false);
            }
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private void UpdateMax(int value)
    {
        while (true)
        {
            int current = Volatile.Read(ref _maxConcurrentHandlers);
            if (value <= current) return;
            if (Interlocked.CompareExchange(ref _maxConcurrentHandlers, value, current) == current) return;
        }
    }

    private static (long? From, long? To) ParseRange(string? header)
    {
        if (string.IsNullOrWhiteSpace(header) ||
            !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return (null, null);

        string spec = header["bytes=".Length..].Split(',')[0].Trim();
        int dash = spec.IndexOf('-');
        if (dash < 0) return (null, null);
        string startText = spec[..dash].Trim();
        string endText = spec[(dash + 1)..].Trim();
        if (!long.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out long start))
            return (null, null);
        if (endText.Length == 0) return (start, null);
        if (!long.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out long end))
            return (null, null);
        return (start, end);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _listener.Stop(); } catch { /* ignore */ }
        try { _cts.Cancel(); } catch { /* ignore */ }
        try { await _acceptLoop.ConfigureAwait(false); } catch { /* ignore */ }

        Task[] tasks;
        lock (_taskLock) tasks = _handlerTasks.ToArray();
        try { await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(2000)).ConfigureAwait(false); } catch { /* ignore */ }
        _cts.Dispose();
    }
}
