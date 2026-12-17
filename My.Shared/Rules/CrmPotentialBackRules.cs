namespace My.Shared.Rules;

/// <summary>Where the potential detail page's Back button returns to, from the "from" query string value
/// set by the screen (Pipeline, Board, a dashboard widget) that opened it.</summary>
public static class CrmPotentialBackRules
{
    public const string Default = "crm";

    /// <summary>Only a same-app relative path is accepted. A ':' is rejected outright rather than only
    /// "://" or "//", because every URI scheme (javascript:, data:, mailto:, http:, ...) requires a ':'
    /// and some, like "javascript:alert(1)", need neither "//" nor "\". A real in-app path never needs
    /// a literal ':' - EscapeDataString already percent-encodes one if it legitimately occurred in a
    /// route segment or query value - so this also can't reject a real target.</summary>
    public static string Resolve(string? from)
    {
        if (string.IsNullOrWhiteSpace(from))
            return Default;

        var trimmed = from.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.Contains(':')
            || trimmed.Contains('\\'))
            return Default;

        return trimmed;
    }
}
