namespace MirrorSpeed.Models;

public enum TargetKind
{
    /// <summary>github.com/owner/repo/releases/download/tag/asset</summary>
    ReleaseAsset,
    /// <summary>github.com/owner/repo or /releases or /releases/tag/...</summary>
    Repo,
    ReleasePage,
    Archive,
    Raw,
    Blob,
    Tree,
    Gist,
    GistFile,
    WebPage
}

public sealed class GitHubTarget
{
    public TargetKind Kind { get; init; }
    public string OriginalUrl { get; init; } = "";
    public string Owner { get; init; } = "";
    public string Repo { get; init; } = "";

    /// <summary>分支 / 标签名（用于 raw、blob、archive、tree）。</summary>
    public string? Ref { get; init; }

    /// <summary>仓库内相对路径（raw / blob，已解码）。</summary>
    public string? Path { get; init; }

    /// <summary>Release 的 tag（/releases/tag/xxx 或 release asset）。</summary>
    public string? Tag { get; init; }

    /// <summary>Release 附件文件名。</summary>
    public string? AssetName { get; init; }

    /// <summary>可直接下载的 raw 地址。</summary>
    public string? RawUrl { get; init; }

    /// <summary>用于展示的文件名。</summary>
    public string? DisplayName { get; init; }

    /// <summary>Gist id。</summary>
    public string? GistId { get; init; }

    public bool NeedsApi => Kind is TargetKind.Repo or TargetKind.ReleasePage or TargetKind.Gist;

    public string RepoKey => $"{Owner}/{Repo}".ToLowerInvariant();
}
