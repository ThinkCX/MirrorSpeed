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
}

/// <summary>
/// 在线更新镜像列表。支持两种格式：
/// 1) MirrorSpeed 自有格式：{ "mirrors": [ { "name", "prefix", "release", "raw", "archive", "clone", "gist", "api", "note" } ] }
/// 2) 社区汇总格式：{ "github_mirrors": { "urls": [ "https://xxx" ] } } 或纯字符串数组（新镜像会先探测可用性）。
/// </summary>
public sealed class MirrorUpdateService
{
    private readonly HttpClient _http;
    private readonly HealthCheckService _health;

    private sealed class RemoteMirror
    {
        public string Prefix = "";
        public string? Name;
        public string? Note;
        public bool ExplicitCapabilities;
        public bool Release = true, Raw = true, Archive = true, Clone = true, Gist = true, Api;
    }

    public MirrorUpdateService(HealthCheckService health)
    {
        _health = health;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 6,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MirrorSpeed/1.0");
    }

    public async Task<MirrorUpdateResult> UpdateAsync(AppSettings settings, string? url, CancellationToken ct = default)
    {
        var target = (url ?? "").Trim();
        if (target.Length == 0)
            return new MirrorUpdateResult { Success = false, Message = "请填写列表地址" };
        if (!Uri.TryCreate(target, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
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
            text = await FetchAsync(urls, settings, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new MirrorUpdateResult { Success = false, Message = ex.Message };
        }

        List<RemoteMirror> remote;
        try
        {
            remote = Parse(text);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return new MirrorUpdateResult { Success = false, Message = "格式无法识别：" + ex.Message };
        }

        int added = 0, updated = 0, skipped = 0;
        foreach (var r in remote)
        {
            ct.ThrowIfCancellationRequested();
            var host = new Uri(r.Prefix).Host.ToLowerInvariant();
            var existing = settings.Mirrors.FirstOrDefault(m =>
                Uri.TryCreate(m.Prefix, UriKind.Absolute, out var mu) &&
                string.Equals(mu.Host, host, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                if (existing.Custom || !r.ExplicitCapabilities) continue;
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

            var candidate = new MirrorConfig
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

            if (!r.ExplicitCapabilities)
            {
                // 只有域名、没有能力声明的社区列表：先验证是否真的能代理 raw 文件
                var probe = await _health.CheckAsync(
                    candidate.NormalizedPrefix + "https://raw.githubusercontent.com/octocat/Hello-World/master/README",
                    ct).ConfigureAwait(false);
                if (!probe.Ok)
                {
                    skipped++;
                    continue;
                }
                candidate.Note ??= "来自在线更新（已验证 raw 可用）";
            }
            else
            {
                candidate.Note ??= "来自在线更新";
            }

            settings.Mirrors.Add(candidate);
            added++;
        }

        settings.UpdateUrl = target;
        settings.LastUpdateLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        SettingsService.Normalize(settings);

        string msg;
        if (added == 0 && updated == 0)
            msg = skipped > 0
                ? $"未新增（{skipped} 个不可用）"
                : "已是最新";
        else
            msg = $"新增 {added} · 更新 {updated}" + (skipped > 0 ? $" · 跳过 {skipped}" : "");

        return new MirrorUpdateResult { Success = true, Message = msg, Added = added, Updated = updated, Skipped = skipped };
    }

    private async Task<string> FetchAsync(IReadOnlyList<string> urls, AppSettings settings, CancellationToken ct)
    {
        var candidates = new List<string>();
        foreach (var u in urls)
        {
            candidates.Add(u);
            if (IsGitHubHost(u))
            {
                foreach (var m in settings.Mirrors.Where(m => m.Enabled))
                {
                    var proxied = m.NormalizedPrefix + u;
                    if (!candidates.Contains(proxied, StringComparer.OrdinalIgnoreCase)) candidates.Add(proxied);
                }
            }
        }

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

    private static bool IsGitHubHost(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        var h = uri.Host.ToLowerInvariant();
        return h == "github.com" || h.EndsWith(".github.com") || h == "githubusercontent.com" || h.EndsWith(".githubusercontent.com");
    }

    private static List<RemoteMirror> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<RemoteMirror>();

        if (root.ValueKind == JsonValueKind.Array)
        {
            ParseArray(root, list);
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (TryProp(root, "mirrors", out var mirrorsEl) && mirrorsEl.ValueKind == JsonValueKind.Array)
            {
                ParseArray(mirrorsEl, list);
            }
            else if (TryProp(root, "github_mirrors", out var gm))
            {
                if (gm.ValueKind == JsonValueKind.Array) ParseArray(gm, list);
                else if (gm.ValueKind == JsonValueKind.Object && TryProp(gm, "urls", out var urls) && urls.ValueKind == JsonValueKind.Array)
                    ParseArray(urls, list);
            }
            else if (TryProp(root, "prefixes", out var pf) && pf.ValueKind == JsonValueKind.Array)
            {
                ParseArray(pf, list);
            }
            else if (TryProp(root, "urls", out var us) && us.ValueKind == JsonValueKind.Array)
            {
                ParseArray(us, list);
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

        if (list.Count == 0) throw new FormatException("列表中没有可用的镜像地址");
        return list;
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
        // 如果只声明了一部分能力，未声明的按 false 处理更安全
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
