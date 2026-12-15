namespace My.Shared.Rules;

/// <summary>Where the potential detail page's Back button returns to, from the "from" query string value
/// set by the screen (Pipeline, Board, a dashboard widget) that opened it.</summary>
public static class CrmPotentialBackRules
{
    public const string Default = "crm";

    /// <summary>Only a same-app relative path is accepted, so a crafted "from" value in a shared link
    /// can't redirect the user off-site.</summary>
    public static string Resolve(string? from)
    {
        if (string.IsNullOrWhiteSpace(from))
            return Default;

        var trimmed = from.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.Contains("://", StringComparison.Ordinal))
            return Default;

        return trimmed;
    }
}
