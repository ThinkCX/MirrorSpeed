using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

/// <summary>解析候选 IP，并以真实 TCP + TLS 握手选出可用且延迟最低的地址。</summary>
public sealed class GitHubAccessProbeService
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2.5);
    private const int MaxConcurrency = 24;

    private readonly GitHubAddressResolver _resolver;

    public GitHubAccessProbeService(GitHubAddressResolver? resolver = null) =>
        _resolver = resolver ?? new GitHubAddressResolver();

    public async Task<GitHubAccessPlan> OptimizeAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var total = Stopwatch.StartNew();
        var domains = GitHubAccessDomains.All;
        progress?.Report("正在解析 GitHub 域名…");
        var candidates = await _resolver.ResolveAsync(domains, ct).ConfigureAwait(false);

        var jobs = new List<(string Domain, string Ip)>();
        foreach (var domain in domains)
        {
            if (!candidates.TryGetValue(domain, out var ips)) continue;
            foreach (var ip in ips) jobs.Add((domain, ip));
        }

        var plan = new GitHubAccessPlan
        {
            CandidateCount = jobs.Count,
            FailedDomains = domains.ToList()
        };
        if (jobs.Count == 0)
        {
            plan.ElapsedMs = total.ElapsedMilliseconds;
            return plan;
        }

        progress?.Report($"正在测试 {jobs.Count} 个候选 IP…");
        using var gate = new SemaphoreSlim(MaxConcurrency);
        var tasks = jobs.Select(async job =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await ProbeAsync(job.Domain, job.Ip, ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var best = new Dictionary<string, GitHubAccessMapping>(StringComparer.OrdinalIgnoreCase);
        foreach (var result in results)
        {
            if (result == null) continue;
            if (!best.TryGetValue(result.Domain, out var current) ||
                result.LatencyMs < current.LatencyMs)
                best[result.Domain] = result;
        }

        foreach (var domain in domains)
        {
            if (best.TryGetValue(domain, out var mapping))
            {
                plan.Mappings.Add(mapping);
                plan.FailedDomains.Remove(domain);
            }
        }

        plan.ElapsedMs = total.ElapsedMilliseconds;
        return plan;
    }

    private static async Task<GitHubAccessMapping?> ProbeAsync(
        string domain, string ip, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(ProbeTimeout);
            using var tcp = new TcpClient(AddressFamily.InterNetwork);
            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(IPAddress.Parse(ip), 443, cts.Token).ConfigureAwait(false);
            using var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = domain,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            }, cts.Token).ConfigureAwait(false);
            sw.Stop();
            return new GitHubAccessMapping
            {
                Domain = domain,
                Ip = ip,
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
