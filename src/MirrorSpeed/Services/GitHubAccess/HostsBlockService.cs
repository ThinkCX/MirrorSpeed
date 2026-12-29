using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MirrorSpeed.Models;

namespace MirrorSpeed.Services;

/// <summary>读写 hosts 中带明确起止标记的 MirrorSpeed 区块，不触碰其他内容。</summary>
public static class HostsBlockService
{
    public const string StartMarker = "# >>> MirrorSpeed GitHub Access Start >>>";
    public const string EndMarker = "# <<< MirrorSpeed GitHub Access End <<<";
    private const string Latin1Bom = "\u00EF\u00BB\u00BF";
    private const string UnicodeBom = "\uFEFF";

    public static string BuildBlock(IReadOnlyList<GitHubAccessMapping> mappings, DateTimeOffset appliedAt)
    {
        var nl = Environment.NewLine;
        var sb = new StringBuilder();
        sb.Append(StartMarker).Append(nl);
        sb.Append("# Managed by MirrorSpeed. Disable GitHub acceleration in the app to remove this block.").Append(nl);
        sb.Append("# Updated: ")
            .Append(appliedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))
            .Append(nl);
        for (int i = 0; i < mappings.Count; i++)
        {
            var m = mappings[i];
            sb.Append(m.Ip).Append(' ').Append(m.Domain);
            if (i < mappings.Count - 1) sb.Append(nl);
        }
        if (mappings.Count > 0) sb.Append(nl);
        sb.Append(EndMarker);
        return sb.ToString();
    }

    /// <summary>验证将由提权助手写入的区块：只允许已知 GitHub 域名与公网 IPv4。</summary>
    public static bool IsValidManagedBlock(string text, out List<GitHubAccessMapping> mappings)
    {
        mappings = new List<GitHubAccessMapping>();
        if (string.IsNullOrWhiteSpace(text)) return false;
        var body = StripBom(text, out _).Trim();
        var lines = GetLines(body);
        int start = -1, end = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (t == StartMarker)
            {
                if (start >= 0) return false;
                start = i;
            }
            else if (t == EndMarker)
            {
                if (start < 0 || end >= 0) return false;
                end = i;
            }
        }
        if (start < 0 || end <= start) return false;

        for (int i = 0; i < start; i++)
            if (lines[i].Trim().Length > 0) return false;
        for (int i = end + 1; i < lines.Count; i++)
            if (lines[i].Trim().Length > 0) return false;

        for (int i = start + 1; i < end; i++)
        {
            var t = lines[i].Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            if (!TryParseMappingLine(t, requireAllowedDomain: true, out var mapping) || mapping == null)
                return false;
            mappings.Add(mapping);
        }
        return mappings.Count > 0;
    }

    public static string Apply(string hosts, string block)
    {
        if (!IsValidManagedBlock(block, out _))
            throw new ArgumentException("无效的 MirrorSpeed hosts 区块", nameof(block));

        var body = StripBom(hosts, out var bom);
        var nl = DetectNewline(body);
        var existingLines = RemoveManagedBlockLines(GetLines(body));
        var blockLines = GetLines(StripBom(block, out _).Trim());
        var combined = new List<string>(blockLines.Count + existingLines.Count);
        combined.AddRange(blockLines);
        combined.AddRange(existingLines);
        return bom + string.Join(nl, combined);
    }

    public static string Remove(string hosts)
    {
        var body = StripBom(hosts, out var bom);
        if (!ContainsBlock(body)) return hosts;
        var nl = DetectNewline(body);
        var kept = RemoveManagedBlockLines(GetLines(body));
        return bom + string.Join(nl, kept);
    }

    public static bool ContainsBlock(string hosts)
    {
        if (string.IsNullOrEmpty(hosts)) return false;
        var body = StripBom(hosts, out _);
        bool inBlock = false;
        foreach (var line in GetLines(body))
        {
            var t = line.Trim();
            if (!inBlock && t == StartMarker) inBlock = true;
            else if (inBlock && t == EndMarker) return true;
        }
        return false;
    }

    /// <summary>读取 hosts 中 MirrorSpeed 区块的映射与更新时间；区块不存在或格式错误时返回 false。</summary>
    public static bool TryParseMappings(
        string hosts, out List<GitHubAccessMapping> mappings, out DateTimeOffset? updatedAt)
    {
        mappings = new List<GitHubAccessMapping>();
        updatedAt = null;
        var body = StripBom(hosts, out _);
        var lines = GetLines(body);
        bool inBlock = false;
        bool found = false;
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (!inBlock)
            {
                if (t == StartMarker) inBlock = true;
                continue;
            }
            if (t == EndMarker)
            {
                inBlock = false;
                found = true;
                continue;
            }
            if (t.StartsWith("# Updated:", StringComparison.Ordinal))
            {
                var value = t["# Updated:".Length..].Trim();
                if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                        DateTimeStyles.AllowWhiteSpaces, out var parsed))
                    updatedAt = parsed;
                continue;
            }
            if (t.Length == 0 || t.StartsWith('#')) continue;
            if (!TryParseMappingLine(t, requireAllowedDomain: false, out var mapping) || mapping == null)
                return false;
            mappings.Add(mapping);
        }
        return found && !inBlock;
    }

    /// <summary>返回 hosts 中位于 MirrorSpeed 区块之外、与目标域名冲突的条目。</summary>
    public static List<string> FindOtherEntries(string hosts, IEnumerable<string> domains)
    {
        var wanted = new HashSet<string>(domains, StringComparer.OrdinalIgnoreCase);
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var body = StripBom(hosts, out _);
        bool inBlock = false;
        foreach (var raw in GetLines(body))
        {
            var line = raw.Trim();
            if (!inBlock && line == StartMarker)
            {
                inBlock = true;
                continue;
            }
            if (inBlock)
            {
                if (line == EndMarker) inBlock = false;
                continue;
            }
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash].Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (!IPAddress.TryParse(parts[0], out var addr) ||
                addr.AddressFamily != AddressFamily.InterNetwork)
                continue;
            for (int i = 1; i < parts.Length; i++)
                if (wanted.Contains(parts[i])) found.Add(parts[i]);
        }
        return found.ToList();
    }

    private static List<string> RemoveManagedBlockLines(List<string> lines)
    {
        var kept = new List<string>();
        bool inBlock = false;
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (!inBlock)
            {
                if (t == StartMarker)
                {
                    inBlock = true;
                    continue;
                }
                kept.Add(line);
            }
            else if (t == EndMarker)
            {
                inBlock = false;
            }
        }
        if (inBlock)
            throw new InvalidDataException("hosts 中的 MirrorSpeed 区块缺少结束标记。");
        return kept;
    }

    private static bool TryParseMappingLine(
        string line, bool requireAllowedDomain, out GitHubAccessMapping? mapping)
    {
        mapping = null;
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return false;
        if (!IPAddress.TryParse(parts[0], out var addr) ||
            addr.AddressFamily != AddressFamily.InterNetwork ||
            !GitHubAddressResolver.IsPublicIPv4(addr))
            return false;
        var domain = parts[1];
        if (domain.Length == 0 || domain.Any(char.IsWhiteSpace)) return false;
        if (requireAllowedDomain && !GitHubAccessDomains.Contains(domain)) return false;
        mapping = new GitHubAccessMapping { Ip = addr.ToString(), Domain = domain };
        return true;
    }

    private static string StripBom(string text, out string bom)
    {
        if (text.StartsWith(Latin1Bom, StringComparison.Ordinal))
        {
            bom = Latin1Bom;
            return text[Latin1Bom.Length..];
        }
        if (text.StartsWith(UnicodeBom, StringComparison.Ordinal))
        {
            bom = UnicodeBom;
            return text[1..];
        }
        bom = "";
        return text;
    }

    private static string DetectNewline(string text)
    {
        if (text.Contains("\r\n", StringComparison.Ordinal)) return "\r\n";
        if (text.Contains('\n')) return "\n";
        if (text.Contains('\r')) return "\r";
        return Environment.NewLine;
    }

    private static List<string> GetLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
}
