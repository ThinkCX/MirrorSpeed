using System.Text.Json.Serialization;

namespace MirrorSpeed.Models;

public sealed class MirrorConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Prefix { get; set; } = "";
    public bool Enabled { get; set; } = true;

    /// <summary>是否支持 Release 附件代理下载。</summary>
    public bool Release { get; set; } = true;

    /// <summary>是否支持 raw.githubusercontent.com 文件代理。</summary>
    public bool Raw { get; set; } = true;

    /// <summary>是否支持 archive / codeload 源码包代理。</summary>
    public bool Archive { get; set; } = true;

    /// <summary>是否支持 git clone 代理（HTTPS）。</summary>
    public bool Clone { get; set; } = true;

    /// <summary>是否支持 gist raw 文件代理。</summary>
    public bool Gist { get; set; } = true;

    /// <summary>是否支持 api.github.com 代理。</summary>
    public bool Api { get; set; }

    /// <summary>用户手动添加的镜像。</summary>
    public bool Custom { get; set; }

    public string? Note { get; set; }

    [JsonIgnore]
    public string NormalizedPrefix
    {
        get
        {
            var p = (Prefix ?? "").Trim();
            if (p.Length == 0) return "";
            return p.EndsWith('/') ? p : p + "/";
        }
    }

    [JsonIgnore]
    public string Host
    {
        get
        {
            if (Uri.TryCreate(NormalizedPrefix, UriKind.Absolute, out var uri)) return uri.Host.ToLowerInvariant();
            return NormalizedPrefix;
        }
    }

    public MirrorConfig Copy() => (MirrorConfig)MemberwiseClone();
}
