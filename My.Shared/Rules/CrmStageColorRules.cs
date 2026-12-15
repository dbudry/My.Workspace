namespace My.Shared.Rules;

/// <summary>
/// A CRM Manager picks a stage's color from a fixed 5-color palette (not an open color
/// wheel). The same color may be reused on more than one stage.
/// </summary>
public static class CrmStageColorRules
{
    public const string FallbackGray = "#9e9e9e";

    public static readonly IReadOnlyList<(string Name, string Hex)> Palette =
    [
        ("Red", "#f44336"),
        ("Orange", "#ff9800"),
        ("Yellow", "#fdd835"),
        ("Blue", "#2196f3"),
        ("Green", "#4caf50")
    ];

    public static bool IsValid(string? colorHex) =>
        string.IsNullOrEmpty(colorHex)
        || Palette.Any(color => string.Equals(color.Hex, colorHex, StringComparison.OrdinalIgnoreCase));

    public static string Resolve(string? colorHex) =>
        string.IsNullOrEmpty(colorHex) ? FallbackGray : colorHex;

    /// <summary>
    /// Black or white, whichever reads better as text painted directly on top of
    /// <paramref name="colorHex"/> (e.g. a filled/selected stage chip) — unlike <see cref="TintText"/>,
    /// which always pairs with the pale <see cref="Tint"/>, a raw palette color can be light (yellow)
    /// or dark (red/blue/green), so the contrasting text color has to be picked per color.
    /// </summary>
    public static string ContrastText(string? colorHex)
    {
        var hex = Resolve(colorHex).TrimStart('#');
        var r = Convert.ToInt32(hex[..2], 16);
        var g = Convert.ToInt32(hex[2..4], 16);
        var b = Convert.ToInt32(hex[4..6], 16);
        var luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
        return luminance > 0.6 ? "#000000" : "#ffffff";
    }

    /// <summary>
    /// Dark, readable text color to pair with <see cref="Tint"/> — the tint is always pale, so the
    /// text needs to stay dark regardless of whether the surrounding page is in light or dark mode.
    /// </summary>
    public const string TintText = "#2a2a2a";

    /// <summary>
    /// A soft pastel version of the stage color, blended toward white like Excel's own built-in
    /// cell styles (Good/Bad/Neutral), for highlighting a row on screen or in a file export (CSV
    /// can't carry color, but Excel/PDF can). Blending toward the raw saturated palette hex, or
    /// toward a dark theme's near-black surface, reads as either too intense or a muddy brown —
    /// a dark yellow/orange is physically an olive/brown, in any color space. A fixed pale tint
    /// with forced dark text, like a chip, avoids that regardless of the surrounding theme.
    /// </summary>
    public static string Tint(string? colorHex, double whiteBlend = 0.70)
    {
        var hex = Resolve(colorHex).TrimStart('#');
        var r = Convert.ToInt32(hex[..2], 16);
        var g = Convert.ToInt32(hex[2..4], 16);
        var b = Convert.ToInt32(hex[4..6], 16);
        int Mix(int channel) => (int)Math.Round(channel * (1 - whiteBlend) + 255 * whiteBlend);
        return $"#{Mix(r):X2}{Mix(g):X2}{Mix(b):X2}";
    }
}
