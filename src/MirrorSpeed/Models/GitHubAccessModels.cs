namespace MirrorSpeed.Models;

/// <summary>一条 GitHub 域名的 Hosts 映射。</summary>
public sealed class GitHubAccessMapping
{
    public string Domain { get; set; } = "";
    public string Ip { get; set; } = "";
    public long LatencyMs { get; set; }
}

/// <summary>最近一次成功应用的访问加速状态。</summary>
public sealed class GitHubAccessState
{
    public bool Active { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
    public List<GitHubAccessMapping> Mappings { get; set; } = new();
}

/// <summary>一次 IP 优选的结果。</summary>
public sealed class GitHubAccessPlan
{
    public List<GitHubAccessMapping> Mappings { get; set; } = new();
    public List<string> FailedDomains { get; set; } = new();
    public int CandidateCount { get; set; }
    public long ElapsedMs { get; set; }
}
