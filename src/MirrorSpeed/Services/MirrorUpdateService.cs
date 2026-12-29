using System.IO;
using System.Net.Http;
using System.Text.Json;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

public sealed class MirrorUpdateResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public int Added { get; init; }
    public int Updated { get; init; }
    public int Skipped { get; init; }
    public int Version { get; init; }
}

/// <summary>
/// 在线更新镜像列表。支持：
/// 1) MirrorSpeed 自有格式：{ "version": 2, "mirrors": [ { "name", "prefix", "release", ... } ] }
/// 2) 社区汇总格式：github_mirrors.urls / prefixes / urls / 纯字符串数组。
/// 所有新镜像都必须先做真实目标探测；清单版本低于当前版本时拒绝回滚。
/// </summary>
public sealed class MirrorUpdateService
{
    private readonly HttpClient _http;
    private readonly ChannelProbeService _probe;

    private sealed class RemoteMirror
    {
        public string Prefix = "";
        public string? Name;
        public string? Note;
        public bool ExplicitCapabilities;
        public bool Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api;
    }

    private sealed class RemoteManifest
    {
        public int Version;
        public List<RemoteMirror> Mirrors = new();
    }

    public MirrorUpdateService(ChannelProbeService probe)
    {
        _probe = probe;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 6,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MirrorSpeed/1.2");
    }

    public async Task<MirrorUpdateResult> UpdateAsync(AppSettings settings, string? url, CancellationToken ct = default)
    {
        var target = (url ?? "").Trim();
        if (target.Length == 0)
            return new MirrorUpdateResult { Success = false, Message = "请填写列表地址" };
        if (!Uri.TryCreate(target, UriKind.Absolute, out var u) ||
            (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            return new MirrorUpdateResult { Success = false, Message = "地址无效" };

        var urls = new List<string> { target };
        if (DefaultMirrors.DefaultUpdateUrl.Length > 0 &&
            string.Equals(target, DefaultMirrors.DefaultUpdateUrl, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var b in DefaultMirrors.DefaultUpdateBackupUrls)
                if (!string.Equals(b, target, StringComparison.OrdinalIgnoreCase)) urls.Add(b);
        }

        string text;
        try
        {
            text = await FetchAsync(urls, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new MirrorUpdateResult { Success = false, Message = ex.Message };
        }

        RemoteManifest remote;
        try
        {
            remote = Parse(text);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return new MirrorUpdateResult { Success = false, Message = "格式无法识别：" + ex.Message };
        }

        if (remote.Version > 0 && remote.Version < settings.ManifestVersion)
        {
            return new MirrorUpdateResult
            {
                Success = false,
                Version = remote.Version,
                Message = $"清单版本过旧（远端 v{remote.Version}，当前 v{settings.ManifestVersion}），已拒绝回滚"
            };
        }

        int added = 0, updated = 0, skipped = 0;
        foreach (var r in remote.Mirrors)
        {
            ct.ThrowIfCancellationRequested();
            var host = new Uri(r.Prefix).Host.ToLowerInvariant();
            var existing = settings.Mirrors.FirstOrDefault(m =>
                Uri.TryCreate(m.Prefix, UriKind.Absolute, out var mu) &&
                string.Equals(mu.Host, host, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                if (existing.Custom || !r.ExplicitCapabilities) continue;

                bool capsChanged = existing.Release != r.Release || existing.Raw != r.Raw ||
                                   existing.Archive != r.Archive || existing.Clone != r.Clone ||
                                   existing.Gist != r.Gist || existing.Api != r.Api;

                if (capsChanged)
                {
                    // 不直接相信远端声称的能力；新增/变更的能力必须逐项拿真实 GitHub 目标验证。
                    var capProbe = await VerifyCapabilitiesAsync(r, host, ct).ConfigureAwait(false);
                    if (!capProbe.AllRequestedVerified)
                    {
                        skipped++;
                        continue;
                    }
                }

                existing.Release = r.Release;
                existing.Raw = r.Raw;
                existing.Archive = r.Archive;
                existing.Clone = r.Clone;
                existing.Gist = r.Gist;
                existing.Api = r.Api;
                if (!string.IsNullOrWhiteSpace(r.Name)) existing.Name = r.Name!;
                existing.Note = string.IsNullOrWhiteSpace(r.Note) ? existing.Note : r.Note;
                updated++;
                continue;
            }

            var verified = await VerifyCapabilitiesAsync(r, host, ct).ConfigureAwait(false);
            if (!verified.AnyVerified)
            {
                skipped++;
                continue;
            }

            var candidate = verified.Config;
            candidate.Note ??= "来自在线更新（已实测）";
            if (!verified.AllRequestedVerified)
                candidate.Note += " · 部分能力未通过验证已停用";
            candidate.Enabled = true;
            settings.Mirrors.Add(candidate);
            added++;
        }

        if (remote.Version > settings.ManifestVersion)
            settings.ManifestVersion = remote.Version;
        settings.UpdateUrl = target;
        settings.LastUpdateLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        SettingsService.Normalize(settings);

        string msg;
        if (added == 0 && updated == 0)
            msg = skipped > 0
                ? $"未新增（{skipped} 个不可用或无法验证）"
                : "已是最新";
        else
            msg = $"新增 {added} · 更新 {updated}" + (skipped > 0 ? $" · 跳过 {skipped}" : "");
        if (remote.Version > 0) msg += $" · 清单 v{remote.Version}";

        return new MirrorUpdateResult
        {
            Success = true,
            Message = msg,
            Added = added,
            Updated = updated,
            Skipped = skipped,
            Version = remote.Version
        };
    }

    private static MirrorConfig ToConfig(RemoteMirror r, string host) => new()
    {
        Id = host.Replace('.', '-'),
        Name = string.IsNullOrWhiteSpace(r.Name) ? host : r.Name!,
        Prefix = r.Prefix,
        Enabled = true,
        Release = r.Release,
        Raw = r.Raw,
        Archive = r.Archive,
        Clone = r.Clone,
        Gist = r.Gist,
        Api = r.Api,
        Note = r.Note
    };

    private sealed record CapabilityVerification(MirrorConfig Config, bool AnyVerified, bool AllRequestedVerified);

    private async Task<CapabilityVerification> VerifyCapabilitiesAsync(
        RemoteMirror remote, string host, CancellationToken ct)
    {
        var candidate = ToConfig(remote, host);
        if (!remote.ExplicitCapabilities)
        {
            // 社区纯 URL 列表只说明“它是 gh-proxy 家族前缀”，不应被当作全能镜像。
            candidate.Release = candidate.Archive = candidate.Clone = candidate.Gist = candidate.Api = false;
            candidate.Raw = true;
        }

        bool requestedAny = candidate.Release || candidate.Raw || candidate.Archive ||
                            candidate.Clone || candidate.Gist || candidate.Api;
        bool requestedOk = true;
        var prefix = candidate.NormalizedPrefix;

        if (candidate.Raw)
        {
            candidate.Raw = await ProbeTargetAsync(
                prefix + "https://raw.githubusercontent.com/octocat/Hello-World/master/README", ct).ConfigureAwait(false);
            requestedOk &= candidate.Raw;
        }
        if (candidate.Release)
        {
            candidate.Release = await ProbeTargetAsync(
                prefix + "https://github.com/BurntSushi/ripgrep/releases/download/14.1.1/ripgrep-14.1.1-x86_64-pc-windows-msvc.zip", ct).ConfigureAwait(false);
            requestedOk &= candidate.Release;
        }
        if (candidate.Archive)
        {
            candidate.Archive = await ProbeTargetAsync(
                prefix + "https://github.com/octocat/Hello-World/archive/refs/heads/master.zip", ct).ConfigureAwait(false);
            requestedOk &= candidate.Archive;
        }
        if (candidate.Api)
        {
            candidate.Api = await ProbeTargetAsync(prefix + "https://api.github.com/rate_limit", ct).ConfigureAwait(false);
            requestedOk &= candidate.Api;
        }
        if (candidate.Gist)
        {
            candidate.Gist = await ProbeTargetAsync(
                prefix + "https://gist.githubusercontent.com/octocat/6cad326836d38bd3a7ae/raw/db9c55113504e46fa076e7df3a04ce592e2e86d8/hello_world.rb", ct).ConfigureAwait(false);
            requestedOk &= candidate.Gist;
        }
        if (candidate.Clone)
        {
            candidate.Clone = await ProbeTargetAsync(
                prefix + "https://github.com/octocat/Hello-World.git/info/refs?service=git-upload-pack", ct).ConfigureAwait(false);
            requestedOk &= candidate.Clone;
        }

        bool anyVerified = candidate.Release || candidate.Raw || candidate.Archive ||
                           candidate.Clone || candidate.Gist || candidate.Api;
        return new CapabilityVerification(
            candidate,
            anyVerified,
            requestedAny && requestedOk && anyVerified);
    }

    private async Task<bool> ProbeTargetAsync(string url, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var probe = await _probe.CheckAsync(url, ct).ConfigureAwait(false);
        return probe.Ok;
    }

    private async Task<string> FetchAsync(IReadOnlyList<string> urls, CancellationToken ct)
    {
        // 清单本身不再经第三方镜像中转：否则代理可在直连失败时注入伪造清单，
        // 绕过“来自本仓库”的信任边界。默认备用地址（jsDelivr）是显式配置的第二来源。
        var candidates = urls.Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var errors = new List<string>();
        for (int i = 0; i < candidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(i == 0 ? TimeSpan.FromSeconds(12) : TimeSpan.FromSeconds(9));
            try
            {
                using var resp = await _http.GetAsync(candidates[i], HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    errors.Add($"HTTP {(int)resp.StatusCode}");
                    continue;
                }
                var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(text))
                {
                    errors.Add("空响应");
                    continue;
                }
                if (!text.TrimStart().StartsWith('{') && !text.TrimStart().StartsWith('['))
                {
                    errors.Add("返回内容不是 JSON");
                    continue;
                }
                return text;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                errors.Add("超时");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                errors.Add(ex.Message);
            }
        }

        throw new InvalidOperationException("获取失败：" + string.Join("；", errors.Distinct().Take(2)));
    }

    private static RemoteManifest Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var manifest = new RemoteManifest();

        if (root.ValueKind == JsonValueKind.Array)
        {
            ParseArray(root, manifest.Mirrors);
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (TryProp(root, "version", out var versionEl) &&
                versionEl.ValueKind == JsonValueKind.Number &&
                versionEl.TryGetInt32(out int version) && version > 0)
            {
                manifest.Version = version;
            }

            if (TryProp(root, "mirrors", out var mirrorsEl) && mirrorsEl.ValueKind == JsonValueKind.Array)
            {
                ParseArray(mirrorsEl, manifest.Mirrors);
            }
            else if (TryProp(root, "github_mirrors", out var gm))
            {
                if (gm.ValueKind == JsonValueKind.Array) ParseArray(gm, manifest.Mirrors);
                else if (gm.ValueKind == JsonValueKind.Object && TryProp(gm, "urls", out var urls) && urls.ValueKind == JsonValueKind.Array)
                    ParseArray(urls, manifest.Mirrors);
                else throw new FormatException("github_mirrors 需要 urls 数组");
            }
            else if (TryProp(root, "prefixes", out var pf) && pf.ValueKind == JsonValueKind.Array)
            {
                ParseArray(pf, manifest.Mirrors);
            }
            else if (TryProp(root, "urls", out var us) && us.ValueKind == JsonValueKind.Array)
            {
                ParseArray(us, manifest.Mirrors);
            }
            else
            {
                throw new FormatException("需要 mirrors 数组、github_mirrors.urls 列表或字符串数组");
            }
        }
        else
        {
            throw new FormatException("JSON 根节点必须是对象或数组");
        }

        if (manifest.Mirrors.Count == 0) throw new FormatException("列表中没有可用的镜像地址");
        return manifest;
    }

    private static void ParseArray(JsonElement array, List<RemoteMirror> list)
    {
        foreach (var el in array.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                var prefix = NormalizePrefix(el.GetString());
                if (prefix != null) list.Add(new RemoteMirror { Prefix = prefix, ExplicitCapabilities = false });
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                var r = ParseObject(el);
                if (r != null) list.Add(r);
            }
        }
    }

    private static RemoteMirror? ParseObject(JsonElement el)
    {
        string? rawPrefix = null;
        foreach (var key in new[] { "prefix", "url", "base", "baseUrl" })
        {
            if (TryProp(el, key, out var p) && p.ValueKind == JsonValueKind.String)
            {
                rawPrefix = p.GetString();
                break;
            }
        }
        var prefix = NormalizePrefix(rawPrefix);
        if (prefix == null) return null;

        var r = new RemoteMirror { Prefix = prefix };
        if (TryProp(el, "name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String) r.Name = nameEl.GetString();
        if (TryBool(el, "release", out var b)) { r.Release = b; r.ExplicitCapabilities = true; }
        if (TryBool(el, "raw", out b)) { r.Raw = b; r.ExplicitCapabilities = true; }
        if (TryBool(el, "archive", out b)) { r.Archive = b; r.ExplicitCapabilities = true; }
        if (TryBool(el, "clone", out b)) { r.Clone = b; r.ExplicitCapabilities = true; }
        if (TryBool(el, "gist", out b)) { r.Gist = b; r.ExplicitCapabilities = true; }
        if (TryBool(el, "api", out b)) { r.Api = b; r.ExplicitCapabilities = true; }
        // 如果只声明了一部分能力，未声明的按 false 处理，避免误以为全能。
        if (r.ExplicitCapabilities)
        {
            if (!TryBool(el, "release", out _)) r.Release = false;
            if (!TryBool(el, "raw", out _)) r.Raw = false;
            if (!TryBool(el, "archive", out _)) r.Archive = false;
            if (!TryBool(el, "clone", out _)) r.Clone = false;
            if (!TryBool(el, "gist", out _)) r.Gist = false;
            if (!TryBool(el, "api", out _)) r.Api = false;
        }
        foreach (var key in new[] { "note", "description" })
        {
            if (TryProp(el, key, out var noteEl) && noteEl.ValueKind == JsonValueKind.String)
            {
                r.Note = noteEl.GetString();
                break;
            }
        }
        return r;
    }

    private static string? NormalizePrefix(string? raw)
    {
        var p = (raw ?? "").Trim();
        if (p.Length == 0) return null;
        if (!p.Contains("://", StringComparison.Ordinal)) p = "https://" + p;
        if (!Uri.TryCreate(p, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return null; // 拒绝带凭据的地址
        if (string.IsNullOrEmpty(uri.Host)) return null;
        var s = $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}";
        return s.EndsWith('/') ? s : s + "/";
    }

    private static bool TryProp(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool TryBool(JsonElement obj, string name, out bool value)
    {
        if (TryProp(obj, name, out var el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False))
        {
            value = el.GetBoolean();
            return true;
        }
        value = false;
        return false;
    }
}
