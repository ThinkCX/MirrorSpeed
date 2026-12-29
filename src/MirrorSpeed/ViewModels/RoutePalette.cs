using System.Windows.Media;

namespace MirrorSpeed.ViewModels;

/// <summary>
/// Stable categorical colours for routes and mirrors. These never carry state by themselves:
/// every route token also includes the channel name and a line shape.
/// </summary>
internal static class RoutePalette
{
    private static readonly Brush[] Inks =
    {
        Freeze("#3558C4"), // ultramarine
        Freeze("#006E75"), // teal
        Freeze("#875B0E"), // ochre
        Freeze("#6C50AE"), // violet
        Freeze("#9B4D7A"), // berry
        Freeze("#557636"), // olive
        Freeze("#2C6E9F"), // denim
        Freeze("#59656D"), // slate
        Freeze("#9A4F2E")  // bronze
    };

    private static readonly Brush Direct = Freeze("#35434A");
    private static readonly Brush Neutral = Freeze("#59686D");

    private static readonly Dictionary<string, int> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["xsadwsd"] = 0,
        ["gh.noki"] = 1,
        ["fastgit.cc"] = 2,
        ["gh.monlor"] = 3,
        ["gh-proxy.org"] = 4,
        ["glowp"] = 5,
        ["gh-proxy"] = 6,
        ["blfrp"] = 7,
        ["tvv.tw"] = 8,
        ["jsDelivr"] = 1
    };

    public static Brush ForRoute(string? name, bool isDirect)
    {
        if (isDirect) return Direct;
        if (string.IsNullOrWhiteSpace(name)) return Neutral;
        if (Known.TryGetValue(name, out var index)) return Inks[index];

        uint hash = 2166136261;
        foreach (var ch in name.Trim())
        {
            hash ^= char.ToUpperInvariant(ch);
            hash *= 16777619;
        }
        return Inks[(int)(hash % (uint)Inks.Length)];
    }

    private static Brush Freeze(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
