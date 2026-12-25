using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

public static class DefaultMirrors
{
    /// <summary>默认在线镜像列表地址（由 MirrorSpeed 维护的 mirrors.json 镜像页）。</summary>
    public const string DefaultUpdateUrl = "https://dpaste.com/BHPWQN3HA.txt";

    /// <summary>默认地址失效时的备用镜像页。</summary>
    public static readonly string[] DefaultUpdateBackupUrls =
    {
        "https://paste.rs/oiA2m"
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
        }
    };

    public static object BuildPayload() => new
    {
        version = 1,
        updatedAt = "2026-12-25",
        description = "MirrorSpeed 默认镜像列表。字段：name / prefix / enabled / release / raw / archive / clone / gist / api / note",
        mirrors = Create().Select(m => new
        {
            id = m.Id, name = m.Name, prefix = m.Prefix, enabled = m.Enabled,
            release = m.Release, raw = m.Raw, archive = m.Archive, clone = m.Clone,
            gist = m.Gist, api = m.Api, note = m.Note
        }).ToList()
    };
}
