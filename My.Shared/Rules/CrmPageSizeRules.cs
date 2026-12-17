namespace My.Shared.Rules;

/// <summary>
/// How many potentials the CRM list shows per page. The server pages every request, so a bigger page only
/// means more rows per round trip. The cap keeps a page quick to load and to draw.
/// </summary>
public static class CrmPageSizeRules
{
    public const int Default = 50;
    public const int Max = 100;

    /// <summary>The page sizes the list offers.</summary>
    public static readonly IReadOnlyList<int> Options = [25, 50, 100];

    /// <summary>A usable page size: at least 1 and at most <see cref="Max"/>. Zero or less gives the default.</summary>
    public static int Normalize(int size) => size < 1 ? Default : Math.Min(size, Max);

    /// <summary>A saved choice that is one of the offered sizes, otherwise the default.</summary>
    public static int NormalizeChoice(int size) => Options.Contains(size) ? size : Default;
}
