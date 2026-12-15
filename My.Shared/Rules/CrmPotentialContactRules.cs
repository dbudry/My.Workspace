namespace My.Shared.Rules;

/// <summary>Rules for the additional contacts on a potential (the main contact is separate).</summary>
public static class CrmPotentialContactRules
{
    public const int MaxAdditional = 20;

    /// <summary>
    /// The ids to keep: blank and repeated ids dropped, the main contact left out (it is listed on its own),
    /// order kept as the user gave it.
    /// </summary>
    public static List<string> Normalize(string? primaryContactId, IEnumerable<string?>? ids) =>
        (ids ?? [])
            .Select(id => id?.Trim())
            .Where(id => !string.IsNullOrEmpty(id) && !string.Equals(id, primaryContactId, StringComparison.Ordinal))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Why the additional contacts cannot be saved, or null when they can.</summary>
    public static string? Problem(string? organizationId, string? primaryContactId, IReadOnlyCollection<string> additionalIds)
    {
        if (additionalIds.Count == 0)
            return null;
        if (additionalIds.Count > MaxAdditional)
            return $"A potential can have at most {MaxAdditional} additional contacts.";
        if (string.IsNullOrEmpty(organizationId) || string.IsNullOrEmpty(primaryContactId))
            return "Pick an account and a main contact before adding more contacts.";
        return null;
    }
}
