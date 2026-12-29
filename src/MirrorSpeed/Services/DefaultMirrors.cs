using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

public static class DefaultMirrors
{
    /// <summary>内置清单结构与默认清单版本；低于该版本的远端清单会被拒绝。</summary>
    public const int ManifestVersion = 3;

    /// <summary>默认在线清单：本仓库固定原始地址，不再使用匿名粘贴站。</summary>
    public const string DefaultUpdateUrl = "https://raw.githubusercontent.com/ThinkCX/MirrorSpeed/main/Assets/mirrors.json";

    /// <summary>默认地址失效时的备用 CDN 地址。</summary>
    public static readonly string[] DefaultUpdateBackupUrls =
    {
        "https://cdn.jsdelivr.net/gh/ThinkCX/MirrorSpeed@main/Assets/mirrors.json"
    };

    public static List<MirrorConfig> Create() => new()
    {
        new MirrorConfig
        {
            Id = "xsadwsd", Name = "xsadwsd", Prefix = "https://xsadwsd.kdns.fr/",
            Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api = false,
            Note = "全能 · 实测下载与克隆都快"
        },
        new MirrorConfig
        {
            Id = "gh-noki", Name = "gh.noki", Prefix = "https://gh.noki.icu/",
            Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api = true,
            Note = "全能 · 支持 API 与克隆"
        },
        new MirrorConfig
        {
            Id = "fastgit-cc", Name = "fastgit.cc", Prefix = "https://fastgit.cc/",
            Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api = false,
            Note = "全能 · 下载与克隆均可用"
        },
        new MirrorConfig
        {
            Id = "gh-monlor", Name = "gh.monlor", Prefix = "https://gh.monlor.com/",
            Release = true, Raw = true, Archive = true, Clone = false, Gist = true, Api = false,
            Note = "Release 下载速度快"
        },
        new MirrorConfig
        {
            Id = "gh-proxy-org", Name = "gh-proxy.org", Prefix = "https://gh-proxy.org/",
            Release = true, Raw = true, Archive = true, Clone = false, Gist = true, Api = true,
            Note = "Release 下载速度快 · 支持 API"
        },
        new MirrorConfig
        {
            Id = "glowp", Name = "glowp", Prefix = "https://hub.glowp.xyz/",
            Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api = false,
            Note = "全能备用"
        },
        new MirrorConfig
        {
            Id = "gh-proxy-com", Name = "gh-proxy", Prefix = "https://gh-proxy.com/",
            Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api = true,
            Note = "老牌公益镜像 · 支持克隆与 API"
        },
        new MirrorConfig
        {
            Id = "blfrp", Name = "blfrp", Prefix = "https://g.blfrp.cn/",
            Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api = false,
            Note = "全能备用"
        },
        new MirrorConfig
        {
            Id = "tvv-tw", Name = "tvv.tw", Prefix = "https://tvv.tw/",
            Release = false, Raw = true, Archive = true, Clone = true, Gist = true, Api = true,
            Note = "克隆与 API 备用（Release 下载不可用）"
        },
        new MirrorConfig
        {
            Id = "gh-proxy-edgeone", Name = "gh-proxy EdgeOne", Prefix = "https://edgeone.gh-proxy.org/",
            Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api = true,
            Note = "全生态 · EdgeOne 边缘线路"
        },
        new MirrorConfig
        {
            Id = "ghproxy-net", Name = "ghproxy.net", Prefix = "https://ghproxy.net/",
            Release = true, Raw = true, Archive = true, Clone = true, Gist = false, Api = false,
            Note = "下载与克隆备用 · Release 实测较快"
        },
        new MirrorConfig
        {
            Id = "gh-noki-eu", Name = "gh.noki.eu.org", Prefix = "https://gh.noki.eu.org/",
            Release = true, Raw = true, Archive = true, Clone = false, Gist = true, Api = true,
            Note = "下载与 API 备用（不支持克隆）"
        }
    };

    public static object BuildPayload() => new
    {
        version = ManifestVersion,
        updatedAt = "2026-12-29",
        description = "MirrorSpeed 默认镜像列表。字段：name / prefix / enabled / release / raw / archive / clone / gist / api / note",
        mirrors = Create().Select(m => new
        {
            id = m.Id, name = m.Name, prefix = m.Prefix, enabled = m.Enabled,
            release = m.Release, raw = m.Raw, archive = m.Archive, clone = m.Clone,
            gist = m.Gist, api = m.Api, note = m.Note
        }).ToList()
    };
}
