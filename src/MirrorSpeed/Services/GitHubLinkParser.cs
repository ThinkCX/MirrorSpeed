using System.Text.RegularExpressions;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

/// <summary>把用户粘贴的 GitHub 链接解析成可处理的目标。</summary>
public static class GitHubLinkParser
{
    private static readonly Regex UrlRegex = new(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NameRegex = new(@"^[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
    private static readonly Regex GistIdRegex = new(@"^[0-9a-fA-F]+$", RegexOptions.Compiled);

    public static GitHubTarget? Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var text = input.Trim().Trim('"', '\'', '“', '”', '‘', '’');
        if (text.Length == 0) return null;

        string candidate;
        var m = UrlRegex.Match(text);
        if (m.Success)
        {
            candidate = m.Value;
        }
        else if (Regex.IsMatch(text, @"^(www\.)?(github\.com|raw\.githubusercontent\.com|gist\.github\.com|gist\.githubusercontent\.com|codeload\.github\.com)/", RegexOptions.IgnoreCase))
        {
            candidate = "https://" + text;
        }
        else
        {
            return null;
        }

        candidate = candidate.TrimEnd(')', ']', '}', ',', '.', ';', '，', '。', '；', '、', '》', '」', '”');
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];

        return host switch
        {
            "github.com" => ParseGitHub(uri),
            "raw.githubusercontent.com" => ParseRawHost(uri),
            "gist.github.com" => ParseGist(uri),
            "gist.githubusercontent.com" => ParseGistRaw(uri),
            "codeload.github.com" => ParseCodeload(uri),
            _ => null
        };
    }

    private static GitHubTarget? ParseGitHub(Uri uri)
    {
        var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length < 2) return null;
        var owner = Uri.UnescapeDataString(segs[0]);
        var repo = Uri.UnescapeDataString(segs[1]);
        if (!NameRegex.IsMatch(owner) || !NameRegex.IsMatch(repo)) return null;

        var orig = uri.GetLeftPart(UriPartial.Path);
        if (segs.Length == 2)
        {
            return new GitHubTarget
            {
                Kind = TargetKind.Repo, OriginalUrl = orig, Owner = owner, Repo = repo,
                DisplayName = $"{owner}/{repo}"
            };
        }

        var section = segs[2].ToLowerInvariant();
        switch (section)
        {
            case "releases":
                if (segs.Length >= 6 && segs[3].Equals("download", StringComparison.OrdinalIgnoreCase))
                {
                    var tag = Uri.UnescapeDataString(segs[4]);
                    var asset = Uri.UnescapeDataString(string.Join("/", segs.Skip(5)));
                    return new GitHubTarget
                    {
                        Kind = TargetKind.ReleaseAsset, OriginalUrl = orig, Owner = owner, Repo = repo,
                        Tag = tag, AssetName = asset, DisplayName = asset
                    };
                }
                if (segs.Length >= 5 && segs[3].Equals("tag", StringComparison.OrdinalIgnoreCase))
                {
                    var tag = Uri.UnescapeDataString(string.Join("/", segs.Skip(4)));
                    return new GitHubTarget
                    {
                        Kind = TargetKind.ReleasePage, OriginalUrl = orig, Owner = owner, Repo = repo,
                        Tag = tag, DisplayName = $"{owner}/{repo} · {tag}"
                    };
                }
                return new GitHubTarget
                {
                    Kind = TargetKind.ReleasePage, OriginalUrl = orig, Owner = owner, Repo = repo,
                    DisplayName = $"{owner}/{repo} · Releases"
                };

            case "archive":
            {
                var refName = ExtractArchiveRef(segs);
                var fileName = FileNameFromPath(orig);
                return new GitHubTarget
                {
                    Kind = TargetKind.Archive, OriginalUrl = orig, Owner = owner, Repo = repo,
                    Ref = refName, DisplayName = fileName.Length > 0 ? fileName : $"{repo}.zip"
                };
            }

            case "zipball":
            case "tarball":
            {
                var refName = segs.Length > 3 ? Uri.UnescapeDataString(string.Join("/", segs.Skip(3))) : "";
                var ext = section == "zipball" ? ".zip" : ".tar.gz";
                return new GitHubTarget
                {
                    Kind = TargetKind.Archive, OriginalUrl = orig, Owner = owner, Repo = repo,
                    Ref = refName, DisplayName = $"{repo}-{refName}{ext}"
                };
            }

            case "raw":
            case "blob":
            {
                if (segs.Length < 5) return null;
                var rawUrl = $"https://raw.githubusercontent.com/{segs[0]}/{segs[1]}/{segs[3]}/{string.Join("/", segs.Skip(4))}";
                var pathDecoded = Uri.UnescapeDataString(string.Join("/", segs.Skip(4)));
                var fileName = pathDecoded.Split('/').Last();
                return new GitHubTarget
                {
                    Kind = section == "raw" ? TargetKind.Raw : TargetKind.Blob,
                    OriginalUrl = orig,
                    RawUrl = rawUrl,
                    Owner = owner, Repo = repo,
                    Ref = Uri.UnescapeDataString(segs[3]),
                    Path = pathDecoded,
                    DisplayName = fileName
                };
            }

            case "tree":
                if (segs.Length >= 4)
                {
                    var r = Uri.UnescapeDataString(segs[3]);
                    return new GitHubTarget
                    {
                        Kind = TargetKind.Tree, OriginalUrl = orig, Owner = owner, Repo = repo,
                        Ref = r, DisplayName = $"{repo} @ {r}"
                    };
                }
                break;
        }

        return new GitHubTarget
        {
            Kind = TargetKind.WebPage, OriginalUrl = orig, Owner = owner, Repo = repo,
            DisplayName = $"{owner}/{repo}"
        };
    }

    private static string ExtractArchiveRef(string[] segs)
    {
        // /owner/repo/archive/refs/heads/main.zip  |  /owner/repo/archive/main.zip
        string[] tail = segs.Length >= 6 && segs[3].Equals("refs", StringComparison.OrdinalIgnoreCase)
            ? segs.Skip(5).ToArray()
            : segs.Skip(3).ToArray();
        if (tail.Length == 0) return "";
        var joined = string.Join("/", tail);
        return StripArchiveExt(Uri.UnescapeDataString(joined));
    }

    private static string StripArchiveExt(string name)
    {
        foreach (var ext in new[] { ".tar.gz", ".tar.bz2", ".tar.xz", ".tgz", ".zip" })
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return name[..^ext.Length];
        }
        return name;
    }

    private static string FileNameFromPath(string url)
    {
        try
        {
            var p = new Uri(url).AbsolutePath.TrimEnd('/');
            var last = p.Split('/').LastOrDefault() ?? "";
            return Uri.UnescapeDataString(last);
        }
        catch
        {
            return "";
        }
    }

    private static GitHubTarget? ParseRawHost(Uri uri)
    {
        var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length < 4) return null;
        var owner = Uri.UnescapeDataString(segs[0]);
        var repo = Uri.UnescapeDataString(segs[1]);
        if (!NameRegex.IsMatch(owner) || !NameRegex.IsMatch(repo)) return null;
        var rawUrl = "https://raw.githubusercontent.com/" + string.Join("/", segs);
        var pathDecoded = Uri.UnescapeDataString(string.Join("/", segs.Skip(3)));
        return new GitHubTarget
        {
            Kind = TargetKind.Raw,
            OriginalUrl = rawUrl,
            RawUrl = rawUrl,
            Owner = owner, Repo = repo,
            Ref = Uri.UnescapeDataString(segs[2]),
            Path = pathDecoded,
            DisplayName = pathDecoded.Split('/').Last()
        };
    }

    private static GitHubTarget? ParseGist(Uri uri)
    {
        var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 0) return null;
        var orig = uri.GetLeftPart(UriPartial.Path);

        if (segs.Length >= 3 && segs[2].Equals("raw", StringComparison.OrdinalIgnoreCase))
        {
            var raw = "https://gist.githubusercontent.com/" + string.Join("/", segs);
            var ownerRaw = segs.Length >= 2 ? segs[0] : "";
            var idRaw = segs.Length >= 2 ? segs[1] : segs[0];
            return new GitHubTarget
            {
                Kind = TargetKind.GistFile, OriginalUrl = orig, RawUrl = raw,
                Owner = Uri.UnescapeDataString(ownerRaw),
                Repo = Uri.UnescapeDataString(idRaw),
                GistId = Uri.UnescapeDataString(idRaw),
                DisplayName = Uri.UnescapeDataString(segs[^1])
            };
        }

        var owner = segs.Length >= 2 ? Uri.UnescapeDataString(segs[0]) : "";
        var id = Uri.UnescapeDataString(segs.Length >= 2 ? segs[1] : segs[0]);
        if (!GistIdRegex.IsMatch(id)) return null;
        return new GitHubTarget
        {
            Kind = TargetKind.Gist, OriginalUrl = orig, Owner = owner, Repo = id, GistId = id,
            DisplayName = $"Gist {id[..Math.Min(8, id.Length)]}"
        };
    }

    private static GitHubTarget? ParseGistRaw(Uri uri)
    {
        var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length < 4) return null;
        var orig = uri.GetLeftPart(UriPartial.Path);
        return new GitHubTarget
        {
            Kind = TargetKind.GistFile, OriginalUrl = orig, RawUrl = orig,
            Owner = Uri.UnescapeDataString(segs[0]),
            Repo = Uri.UnescapeDataString(segs[1]),
            GistId = Uri.UnescapeDataString(segs[1]),
            DisplayName = Uri.UnescapeDataString(segs[^1])
        };
    }

    private static GitHubTarget? ParseCodeload(Uri uri)
    {
        var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length < 4) return null;
        var owner = Uri.UnescapeDataString(segs[0]);
        var repo = Uri.UnescapeDataString(segs[1]);
        if (!NameRegex.IsMatch(owner) || !NameRegex.IsMatch(repo)) return null;

        var orig = uri.GetLeftPart(UriPartial.Path);
        var kind = segs[2].ToLowerInvariant(); // zip / tar.gz / legacy.zip / legacy.tar.gz
        var refName = Uri.UnescapeDataString(segs[^1]);
        var ext = kind.Contains("tar") ? ".tar.gz" : ".zip";
        return new GitHubTarget
        {
            Kind = TargetKind.Archive, OriginalUrl = orig, Owner = owner, Repo = repo,
            Ref = refName, DisplayName = $"{repo}-{refName}{ext}"
        };
    }
}
