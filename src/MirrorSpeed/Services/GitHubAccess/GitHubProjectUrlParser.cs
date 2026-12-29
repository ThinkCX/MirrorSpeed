using System.Text.RegularExpressions;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

/// <summary>从浏览器网址或剪贴板文本中识别 GitHub 工程链接，并过滤非仓库页面。</summary>
public static class GitHubProjectUrlParser
{
    private static readonly Regex UrlRegex = new(
        @"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> ReservedOwners = new(StringComparer.OrdinalIgnoreCase)
    {
        "settings", "notifications", "explore", "marketplace", "topics", "collections",
        "sponsors", "login", "signup", "logout", "join", "about", "pricing", "features",
        "security", "enterprise", "team", "orgs", "organizations", "users", "search",
        "account", "identities", "codespaces", "new", "apps", "contact", "site", "readme",
        "customer-stories", "events", "education", "solutions", "resources", "trending",
        "issues", "pulls", "dashboard", "home", "sessions", "sso", "premium", "copilot",
        "github-copilot", "packages", "registry", "releases", "watching", "stars", "pulse",
        "wiki", "projects", "password_reset", "email", "sms"
    };

    public static GitHubTarget? TryParseProject(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;

        var direct = GitHubLinkParser.Parse(input);
        if (IsProject(direct)) return direct;

        foreach (Match match in UrlRegex.Matches(input))
        {
            var candidate = GitHubLinkParser.Parse(match.Value);
            if (IsProject(candidate)) return candidate;
        }
        return null;
    }

    private static bool IsProject(GitHubTarget? target) =>
        target != null &&
        target.Kind is not (TargetKind.Gist or TargetKind.GistFile) &&
        !string.IsNullOrEmpty(target.Owner) &&
        !string.IsNullOrEmpty(target.Repo) &&
        !ReservedOwners.Contains(target.Owner);
}
