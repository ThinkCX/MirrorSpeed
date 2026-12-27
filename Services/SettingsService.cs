using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

public sealed class SettingsService
{
    private static readonly string[] LegacyDefaultUpdateUrls =
    {
        "https://dpaste.com/BHPWQN3HA.txt",
        "https://paste.rs/oiA2m"
    };

    public string SettingsDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MirrorSpeed");

    public string SettingsPath => Path.Combine(SettingsDir, "settings.json");

    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
                var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (s != null)
                {
                    Normalize(s);
                    return s;
                }
            }
        }
        catch
        {
            // 配置损坏时回退到默认配置，不打扰用户
        }

        var fresh = CreateDefault();
        Normalize(fresh);
        return fresh;
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDir);
            Normalize(settings);
            var json = JsonSerializer.Serialize(settings, JsonOpts);
            File.WriteAllText(SettingsPath, json, Encoding.UTF8);
        }
        catch
        {
            // 忽略写入失败（只读目录等极端情况）
        }
    }

    public static AppSettings CreateDefault()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MirrorSpeed");
        return new AppSettings
        {
            UpdateUrl = DefaultMirrors.DefaultUpdateUrl,
            DownloadDir = dir,
            AutoFallback = true,
            AutoCopyVisitedRepoLink = true,
            ManifestVersion = DefaultMirrors.ManifestVersion,
            Mirrors = DefaultMirrors.Create()
        };
    }

    public static void Normalize(AppSettings s)
    {
        if (s.Mirrors == null) s.Mirrors = new List<MirrorConfig>();
        if (s.History == null) s.History = new List<string>();
        if (string.IsNullOrWhiteSpace(s.DownloadDir))
            s.DownloadDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MirrorSpeed");
        var updateUrl = (s.UpdateUrl ?? "").Trim();
        if (updateUrl.Length == 0 ||
            LegacyDefaultUpdateUrls.Any(u => string.Equals(u, updateUrl, StringComparison.OrdinalIgnoreCase)))
            s.UpdateUrl = DefaultMirrors.DefaultUpdateUrl;
        else
            s.UpdateUrl = updateUrl;
        if (s.ManifestVersion <= 0)
            s.ManifestVersion = DefaultMirrors.ManifestVersion;

        var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<MirrorConfig>();
        foreach (var m in s.Mirrors)
        {
            if (m == null) continue;
            m.Prefix = (m.Prefix ?? "").Trim();
            if (!Uri.TryCreate(m.Prefix, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                continue;
            if (!m.Prefix.EndsWith('/')) m.Prefix += "/";
            if (m.Name == null || m.Name.Trim().Length == 0) m.Name = uri.Host;
            m.Name = m.Name.Trim();
            if (string.IsNullOrWhiteSpace(m.Id)) m.Id = uri.Host.Replace('.', '-');
            if (!seenHosts.Add(uri.Host)) continue;
            cleaned.Add(m);
        }
        s.Mirrors = cleaned;
    }
}
