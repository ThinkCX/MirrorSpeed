using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace MirrorSpeed.Services;

public static class Formats
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

    public static string Bytes(double bytes)
    {
        if (double.IsNaN(bytes) || bytes < 0) return "0 B";
        int i = 0;
        while (bytes >= 1024 && i < Units.Length - 1)
        {
            bytes /= 1024;
            i++;
        }
        return i == 0 ? $"{bytes:0} B" : $"{bytes:0.##} {Units[i]}";
    }

    public static string Speed(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0) return "";
        return Bytes(bytesPerSecond) + "/s";
    }

    public static string Count(long value)
    {
        if (value >= 1_000_000) return (value / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M";
        if (value >= 1_000) return (value / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k";
        return value.ToString(CultureInfo.InvariantCulture);
    }

    public static string RelativeDate(DateTimeOffset? date)
    {
        if (date is null) return "";
        var span = DateTimeOffset.Now - date.Value.ToLocalTime();
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} 分钟前";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} 小时前";
        if (span.TotalDays < 30) return $"{(int)span.TotalDays} 天前";
        return date.Value.ToLocalTime().ToString("yyyy-MM-dd");
    }

    public static string SanitizeFileName(string? name)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) n = "download.bin";
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.TrimEnd(' ', '.');
        if (n.Length == 0) n = "download.bin";
        return n.Length > 180 ? n[^180..] : n;
    }

    public static string UniquePath(string dir, string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var candidate = Path.Combine(dir, fileName);
        int i = 1;
        while (File.Exists(candidate) || File.Exists(candidate + ".part") || Directory.Exists(candidate + ".parts"))
        {
            candidate = Path.Combine(dir, $"{baseName} ({i}){ext}");
            i++;
        }
        return candidate;
    }

    public static string FileNameFromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            var last = uri.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() ?? "";
            last = Uri.UnescapeDataString(last);
            return string.IsNullOrWhiteSpace(last) ? "download.bin" : last;
        }
        catch
        {
            return "download.bin";
        }
    }

    public static string ShortHost(string prefix)
    {
        return Uri.TryCreate(prefix, UriKind.Absolute, out var uri) ? uri.Host : prefix;
    }

    public static bool LooksLikeUrl(string text) =>
        Regex.IsMatch(text ?? "", @"^https?://[^\s]+$", RegexOptions.IgnoreCase);

    /// <summary>规范化 GitHub digest / 用户输入：接受带或不带 "sha256:" 前缀的 64 位十六进制。</summary>
    public static string? NormalizeSha256(string? value)
    {
        var s = (value ?? "").Trim();
        if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            s = s.Substring("sha256:".Length).Trim();
        if (s.Length != 64) return null;
        foreach (var c in s)
        {
            if (!Uri.IsHexDigit(c)) return null;
        }
        return s.ToLowerInvariant();
    }
}
