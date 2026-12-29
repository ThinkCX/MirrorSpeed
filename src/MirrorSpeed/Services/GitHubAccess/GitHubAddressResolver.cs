using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace MirrorSpeed.Services;

/// <summary>从系统 DNS 与多个 DoH 服务收集 GitHub 域名的公网 IPv4 候选。</summary>
public sealed class GitHubAddressResolver
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(2.2);
    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly (string Name, string UrlFormat)[] DohProviders =
    {
        ("AliDNS", "https://dns.alidns.com/resolve?name={0}&type=A"),
        ("DNSPod", "https://doh.pub/dns-query?name={0}&type=A"),
        ("Google", "https://dns.google/resolve?name={0}&type=A"),
        ("Cloudflare", "https://cloudflare-dns.com/dns-query?name={0}&type=A")
    };

    public async Task<Dictionary<string, List<string>>> ResolveAsync(
        IReadOnlyList<string> domains, CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(8);
        var tasks = domains.Select(async domain =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await ResolveDomainAsync(domain, ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (domain, ips) in results) map[domain] = ips;
        return map;
    }

    private static async Task<(string Domain, List<string> Ips)> ResolveDomainAsync(
        string domain, CancellationToken ct)
    {
        var tasks = new List<Task<IReadOnlyList<string>>>
        {
            ResolveSystemAsync(domain, ct)
        };
        foreach (var provider in DohProviders)
            tasks.Add(QueryDohAsync(provider.UrlFormat, domain, ct));

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        foreach (var list in results)
        {
            foreach (var ip in list)
            {
                if (seen.Add(ip)) ordered.Add(ip);
            }
        }

        if (ordered.Count > 10) ordered = ordered.Take(10).ToList();
        return (domain, ordered);
    }

    private static async Task<IReadOnlyList<string>> ResolveSystemAsync(string domain, CancellationToken ct)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(domain, ct).ConfigureAwait(false);
            return addresses.Where(IsPublicIPv4).Select(a => a.ToString()).Distinct().ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static async Task<IReadOnlyList<string>> QueryDohAsync(
        string urlFormat, string domain, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(QueryTimeout);
        try
        {
            var url = string.Format(urlFormat, Uri.EscapeDataString(domain));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/dns-json");
            request.Headers.UserAgent.ParseAdd("MirrorSpeed");
            using var response = await Http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Array.Empty<string>();
            var json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return ParseDohJson(json);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Array.Empty<string>();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>解析 application/dns-json 响应中的 A 记录。</summary>
    public static IReadOnlyList<string> ParseDohJson(string json)
    {
        var result = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("Status", out var status) &&
                status.ValueKind == JsonValueKind.Number &&
                status.GetInt32() != 0)
                return result;
            if (!root.TryGetProperty("Answer", out var answers) ||
                answers.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var answer in answers.EnumerateArray())
            {
                if (!answer.TryGetProperty("type", out var type) ||
                    type.ValueKind != JsonValueKind.Number || type.GetInt32() != 1)
                    continue;
                if (!answer.TryGetProperty("data", out var data) ||
                    data.ValueKind != JsonValueKind.String)
                    continue;
                if (IPAddress.TryParse(data.GetString(), out var addr) && IsPublicIPv4(addr))
                    result.Add(addr.ToString());
            }
        }
        catch
        {
            // 单个解析源异常不影响其他候选来源
        }
        return result;
    }

    /// <summary>仅接受可公网路由的 IPv4 地址，过滤本机代理、内网与保留地址。</summary>
    public static bool IsPublicIPv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        if (b[0] == 0 || b[0] == 10 || b[0] == 127) return false;
        if (b[0] == 100 && b[1] is >= 64 and <= 127) return false;
        if (b[0] == 169 && b[1] == 254) return false;
        if (b[0] == 172 && b[1] is >= 16 and <= 31) return false;
        if (b[0] == 192 && b[1] == 168) return false;
        if (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2)) return false;
        if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;
        if (b[0] == 198 && b[1] == 51 && b[2] == 100) return false;
        if (b[0] == 203 && b[1] == 0 && b[2] == 113) return false;
        if (b[0] >= 224) return false;
        return true;
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(3),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }
}
