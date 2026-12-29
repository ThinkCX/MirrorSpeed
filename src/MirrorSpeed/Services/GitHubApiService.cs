using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

public enum GitHubApiErrorKind { NotFound, RateLimited, Network, InvalidResponse }

public sealed class GitHubApiException : Exception
{
    public GitHubApiErrorKind Kind { get; }

    public GitHubApiException(GitHubApiErrorKind kind, string message, Exception? inner = null) : base(message, inner)
    {
        Kind = kind;
    }
}

/// <summary>通过 GitHub REST API 读取 Release / 仓库 / Gist 信息；直连失败时自动走支持 API 的镜像。</summary>
public sealed class GitHubApiService
{
    private readonly HttpClient _http;
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, object?> _cache = new();
    private static readonly object NullMarker = new();

    private sealed record FetchResult<T>(T? Data, int Status, bool NotFound, string? Error) where T : class;

    public GitHubApiService()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 6,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MirrorSpeed/1.0");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
    }

    public async Task<ReleaseInfo?> GetLatestReleaseAsync(string owner, string repo, IReadOnlyList<MirrorConfig> mirrors, CancellationToken ct = default)
    {
        var key = $"latest:{owner}/{repo}".ToLowerInvariant();
        if (TryGetCached<ReleaseInfo>(key, out var cached)) return cached;

        var repoPath = $"https://api.github.com/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}";
        var r = await GetJsonAsync<ReleaseInfo>(repoPath + "/releases/latest", mirrors, ct).ConfigureAwait(false);
        if (r.Data != null)
        {
            Cache(key, r.Data);
            return r.Data;
        }

        if (r.NotFound)
        {
            // 仓库可能只有预发布版本，或根本没有 Release
            var lr = await GetJsonAsync<List<ReleaseInfo>>(repoPath + "/releases?per_page=1", mirrors, ct).ConfigureAwait(false);
            if (lr.Data != null && lr.Data.Count > 0)
            {
                Cache(key, lr.Data[0]);
                return lr.Data[0];
            }
            if (lr.Data != null || lr.NotFound)
            {
                Cache(key, null);
                return null;
            }
            ThrowFor(lr, "获取 Release 信息失败");
        }

        ThrowFor(r, "获取 Release 信息失败");
        return null;
    }

    public async Task<ReleaseInfo> GetReleaseByTagAsync(string owner, string repo, string tag, IReadOnlyList<MirrorConfig> mirrors, CancellationToken ct = default)
    {
        var key = $"tag:{owner}/{repo}:{tag}".ToLowerInvariant();
        if (TryGetCached<ReleaseInfo>(key, out var cached) && cached != null) return cached;

        var url = $"https://api.github.com/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/releases/tags/{Uri.EscapeDataString(tag)}";
        var r = await GetJsonAsync<ReleaseInfo>(url, mirrors, ct).ConfigureAwait(false);
        if (r.Data != null)
        {
            Cache(key, r.Data);
            return r.Data;
        }
        if (r.NotFound)
            throw new GitHubApiException(GitHubApiErrorKind.NotFound, $"未找到标签为「{tag}」的 Release（该标签可能没有发布 Release）");
        ThrowFor(r, "获取 Release 信息失败");
        throw new GitHubApiException(GitHubApiErrorKind.Network, "获取 Release 信息失败");
    }

    public async Task<RepoInfo> GetRepoAsync(string owner, string repo, IReadOnlyList<MirrorConfig> mirrors, CancellationToken ct = default)
    {
        var key = $"repo:{owner}/{repo}".ToLowerInvariant();
        if (TryGetCached<RepoInfo>(key, out var cached) && cached != null) return cached;

        var url = $"https://api.github.com/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}";
        var r = await GetJsonAsync<RepoInfo>(url, mirrors, ct).ConfigureAwait(false);
        if (r.Data != null)
        {
            Cache(key, r.Data);
            return r.Data;
        }
        if (r.NotFound)
            throw new GitHubApiException(GitHubApiErrorKind.NotFound, "仓库不存在或为私有仓库（MirrorSpeed 只支持公开仓库）");
        ThrowFor(r, "获取仓库信息失败");
        throw new GitHubApiException(GitHubApiErrorKind.Network, "获取仓库信息失败");
    }

    public async Task<GistInfo> GetGistAsync(string gistId, IReadOnlyList<MirrorConfig> mirrors, CancellationToken ct = default)
    {
        var key = $"gist:{gistId}".ToLowerInvariant();
        if (TryGetCached<GistInfo>(key, out var cached) && cached != null) return cached;

        var url = $"https://api.github.com/gists/{Uri.EscapeDataString(gistId)}";
        var r = await GetJsonAsync<GistInfo>(url, mirrors, ct).ConfigureAwait(false);
        if (r.Data != null)
        {
            Cache(key, r.Data);
            return r.Data;
        }
        if (r.NotFound)
            throw new GitHubApiException(GitHubApiErrorKind.NotFound, "Gist 不存在或为私密 Gist");
        ThrowFor(r, "获取 Gist 信息失败");
        throw new GitHubApiException(GitHubApiErrorKind.Network, "获取 Gist 信息失败");
    }

    private bool TryGetCached<T>(string key, out T? value) where T : class
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var obj))
            {
                value = obj is T t ? t : null;
                return true;
            }
        }
        value = null;
        return false;
    }

    private void Cache(string key, object? value)
    {
        lock (_cacheLock) _cache[key] = value ?? NullMarker;
    }

    private async Task<FetchResult<T>> GetJsonAsync<T>(string apiUrl, IReadOnlyList<MirrorConfig> mirrors, CancellationToken ct) where T : class
    {
        var targets = new List<(bool Direct, string Url)> { (true, apiUrl) };
        foreach (var m in mirrors.Where(m => m.Enabled && m.Api))
            targets.Add((false, m.NormalizedPrefix + apiUrl));

        string? lastError = null;
        int lastStatus = 0;
        bool sawNotFound = false;

        foreach (var (direct, url) in targets)
        {
            ct.ThrowIfCancellationRequested();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(direct ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(11));
            try
            {
                using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                lastStatus = (int)resp.StatusCode;
                if (resp.IsSuccessStatusCode)
                {
                    await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                    var data = await JsonSerializer.DeserializeAsync<T>(stream, SettingsService.JsonOpts, cts.Token).ConfigureAwait(false);
                    if (data != null) return new FetchResult<T>(data, lastStatus, false, null);
                    lastError = "响应内容不是有效的 JSON";
                }
                else if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    sawNotFound = true;
                    if (direct) break; // 直连明确 404，以直连为准
                    lastError = "HTTP 404";
                }
                else
                {
                    lastError = $"HTTP {lastStatus}";
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lastError = "请求超时";
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or NotSupportedException)
            {
                lastError = ex.Message;
            }
        }

        if (sawNotFound) return new FetchResult<T>(null, 404, true, lastError);
        return new FetchResult<T>(null, lastStatus, false, lastError ?? "未知错误");
    }

    private static void ThrowFor<T>(FetchResult<T> r, string prefix) where T : class
    {
        if (r.NotFound)
            throw new GitHubApiException(GitHubApiErrorKind.NotFound, "未找到对应的 GitHub 资源（仓库或 Release 不存在）");
        if (r.Status is 403 or 429)
            throw new GitHubApiException(GitHubApiErrorKind.RateLimited,
                "GitHub API 访问受限（可能触发了未登录频率限制）。请稍后再试，或直接粘贴具体文件的链接。");
        throw new GitHubApiException(GitHubApiErrorKind.Network,
            $"{prefix}：无法连接 GitHub API（直连与镜像均失败：{r.Error}）。请检查网络后重试。");
    }
}
