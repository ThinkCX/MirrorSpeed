namespace MirrorSpeed.Services;

/// <summary>由 Hosts 优选 IP 覆盖的 GitHub 访问域名。</summary>
public static class GitHubAccessDomains
{
    public static readonly IReadOnlyList<string> All = new[]
    {
        "github.com",
        "api.github.com",
        "codeload.github.com",
        "gist.github.com",
        "raw.githubusercontent.com",
        "gist.githubusercontent.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "media.githubusercontent.com",
        "user-images.githubusercontent.com",
        "avatars.githubusercontent.com",
        "private-user-images.githubusercontent.com",
        "github.githubassets.com",
        "camo.githubusercontent.com"
    };

    public static bool Contains(string domain) =>
        All.Any(d => string.Equals(d, domain, StringComparison.OrdinalIgnoreCase));
}
