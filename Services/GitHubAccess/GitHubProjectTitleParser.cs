using System.Text.RegularExpressions;

namespace MirrorSpeed.Services;

/// <summary>从浏览器窗口标题中提取当前 GitHub 仓库（仅用于本机界面识别）。</summary>
public static class GitHubProjectTitleParser
{
    private const string NamePattern = @"[A-Za-z0-9](?:[A-Za-z0-9._-]{0,38})";
    private const string RepoPattern = @"[A-Za-z0-9._-]{1,100}";

    // “GitHub - owner/repo: 描述” 是最明确的仓库页标题格式。
    private static readonly Regex GitHubPrefixRegex = new(
        @"^GitHub\s*[-–—]\s*(?<owner>" + NamePattern + @")/(?<repo>" + RepoPattern + @")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // GitHub 的列表页/仓库页通常把仓库放在标题末尾：“Issues · owner/repo” 或 “owner/repo · GitHub”。
    private static readonly Regex RepoAfterSeparatorRegex = new(
        @"\s[·•|]\s(?<owner>" + NamePattern + @")/(?<repo>" + RepoPattern + @")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 没有 “GitHub - ” 前缀时，标题可能直接以 “owner/repo” 开头。
    private static readonly Regex RepoAtStartRegex = new(
        @"^(?<owner>" + NamePattern + @")/(?<repo>" + RepoPattern + @")(?=$|[:：]|\s|·)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly char[] TrimChars = { '\uFEFF', ' ', '\t', '\r', '\n' };

    public static (string Owner, string Repo)? TryParse(string? windowTitle)
    {
        if (string.IsNullOrWhiteSpace(windowTitle)) return null;
        var title = windowTitle.Trim(TrimChars);

        var prefix = GitHubPrefixRegex.Match(title);
        if (prefix.Success) return Valid(prefix);

        Match? last = null;
        foreach (Match m in RepoAfterSeparatorRegex.Matches(title))
            last = m;
        if (last != null) return Valid(last);

        var start = RepoAtStartRegex.Match(title);
        return start.Success ? Valid(start) : null;
    }

    private static (string Owner, string Repo)? Valid(Match match)
    {
        var owner = match.Groups["owner"].Value;
        var repo = match.Groups["repo"].Value;
        if (owner.Length is < 1 or > 39 || repo.Length is < 1 or > 100) return null;
        if (repo is "." or "..") return null;
        return (owner, repo);
    }

    public static string BuildRepositoryUrl(string owner, string repo) =>
        $"https://github.com/{owner}/{repo}";
}
