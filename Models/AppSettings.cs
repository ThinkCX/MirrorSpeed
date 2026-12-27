namespace MirrorSpeed.Models;

public sealed class AppSettings
{
    public int Version { get; set; } = 1;

    /// <summary>在线更新镜像列表的地址（JSON）。</summary>
    public string UpdateUrl { get; set; } = "";

    /// <summary>下载保存目录。</summary>
    public string DownloadDir { get; set; } = "";

    /// <summary>某条通道失败时，是否自动切换到下一条通道。</summary>
    public bool AutoFallback { get; set; } = true;

    /// <summary>开启 GitHub 访问加速时，是否自动复制当前访问的仓库链接。</summary>
    public bool AutoCopyVisitedRepoLink { get; set; } = true;

    /// <summary>镜像列表最近一次更新时间（本地时间字符串）。</summary>
    public string? LastUpdateLocal { get; set; }

    /// <summary>当前已接受的镜像清单版本，用于拒绝版本回滚。</summary>
    public int ManifestVersion { get; set; }

    public List<MirrorConfig> Mirrors { get; set; } = new();

    public List<string> History { get; set; } = new();
}
