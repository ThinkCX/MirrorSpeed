using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

/// <summary>根据链接类型与启用的镜像，生成对应的下载 / 克隆通道。</summary>
public static class ChannelBuilder
{
    public static List<ChannelOption> ForFile(GitHubTarget target, IEnumerable<MirrorConfig> mirrors)
    {
        var enabled = mirrors.Where(m => m.Enabled).ToList();
        var list = new List<ChannelOption>();

        switch (target.Kind)
        {
            case TargetKind.ReleaseAsset:
                AddMirrors(list, enabled.Where(m => m.Release), target.OriginalUrl);
                break;

            case TargetKind.Raw:
            case TargetKind.Blob:
                AddMirrors(list, enabled.Where(m => m.Raw), target.RawUrl ?? target.OriginalUrl);
                if (!string.IsNullOrEmpty(target.Owner) && !string.IsNullOrEmpty(target.Repo) &&
                    !string.IsNullOrEmpty(target.Ref) && !string.IsNullOrEmpty(target.Path))
                {
                    list.Add(new ChannelOption(
                        "jsDelivr",
                        JsDelivrUrl(target.Owner, target.Repo, target.Ref, target.Path),
                        "CDN", false, Note: "jsDelivr 全球 CDN，仅支持仓库内单文件"));
                }
                break;

            case TargetKind.Archive:
                AddMirrors(list, enabled.Where(m => m.Archive), target.OriginalUrl);
                break;

            case TargetKind.GistFile:
                AddMirrors(list, enabled.Where(m => m.Gist), target.RawUrl ?? target.OriginalUrl);
                break;
        }

        var directUrl = target.Kind switch
        {
            TargetKind.Raw or TargetKind.Blob or TargetKind.GistFile => target.RawUrl ?? target.OriginalUrl,
            _ => target.OriginalUrl
        };
        list.Add(new ChannelOption("GitHub 直连", directUrl, "直连", true, Note: "不经过第三方，国内速度可能不稳定"));

        // 去重（保持顺序）
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return list.Where(c => seen.Add(c.Url)).ToList();
    }

    public static List<ChannelOption> ForClone(string owner, string repo, IEnumerable<MirrorConfig> mirrors)
    {
        var list = new List<ChannelOption>();
        foreach (var m in mirrors.Where(m => m.Enabled && m.Clone))
        {
            var url = $"{m.NormalizedPrefix}https://github.com/{owner}/{repo}.git";
            list.Add(new ChannelOption(m.Name, url, "镜像", false,
                Command: $"git clone {url}", Note: m.Note ?? m.Host));
        }

        var direct = $"https://github.com/{owner}/{repo}.git";
        list.Add(new ChannelOption("GitHub 直连", direct, "直连", true,
            Command: $"git clone {direct}", Note: "官方源（国内可能较慢）"));
        return list;
    }

    public static GitHubTarget ArchiveFromBranch(string owner, string repo, string branch)
    {
        var url = $"https://github.com/{owner}/{repo}/archive/refs/heads/{EncodeRef(branch)}.zip";
        return ArchiveTarget(owner, repo, url, $"{repo}-{branch.Replace('/', '-')}.zip", branch);
    }

    public static GitHubTarget ArchiveFromTag(string owner, string repo, string tag)
    {
        var url = $"https://github.com/{owner}/{repo}/archive/refs/tags/{EncodeRef(tag)}.zip";
        return ArchiveTarget(owner, repo, url, $"{repo}-{tag.Replace('/', '-')}.zip", tag);
    }

    public static GitHubTarget ArchiveFromRef(string owner, string repo, string refName)
    {
        var url = $"https://github.com/{owner}/{repo}/archive/{EncodeRef(refName)}.zip";
        return ArchiveTarget(owner, repo, url, $"{repo}-{refName.Replace('/', '-')}.zip", refName);
    }

    private static GitHubTarget ArchiveTarget(string owner, string repo, string url, string displayName, string refName) => new()
    {
        Kind = TargetKind.Archive,
        OriginalUrl = url,
        Owner = owner,
        Repo = repo,
        Ref = refName,
        DisplayName = displayName
    };

    public static string JsDelivrUrl(string owner, string repo, string refName, string path)
    {
        var r = EncodeRef(refName);
        var p = string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
        return $"https://cdn.jsdelivr.net/gh/{owner}/{repo}@{r}/{p}";
    }

    private static string EncodeRef(string refName) =>
        string.Join("/", (refName ?? "").Split('/').Select(Uri.EscapeDataString));

    private static void AddMirrors(List<ChannelOption> list, IEnumerable<MirrorConfig> mirrors, string originalUrl)
    {
        foreach (var m in mirrors)
        {
            list.Add(new ChannelOption(m.Name, m.NormalizedPrefix + originalUrl, "镜像", false, Note: m.Note ?? m.Host));
        }
    }
}
