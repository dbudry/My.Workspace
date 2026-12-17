namespace My.Shared.Rules;

/// <summary>
/// Whether a CRM user follows a potential. Two layers, each optional: the system default
/// (Admin) and the user's own personal default. A per-item choice
/// (<see cref="My.DAL.Models.CrmFollow"/>) overrides both. The most specific layer that is
/// set wins. Anyone with a CRM role may follow — there is no separate eligibility gate.
/// </summary>
public static class CrmFollowRules
{
    public const bool DefaultSystemDefault = false;
    public const bool DefaultNotifyOnFollowedActivity = true;

    public static bool IsSystemDefault(string? settingValue) => ParseOr(settingValue, DefaultSystemDefault);

    /// <summary>The effective follow state for one potential and one user.</summary>
    public static bool EffectiveFollow(bool systemDefault, bool? personalDefault, bool? perItemOverride) =>
        perItemOverride ?? personalDefault ?? systemDefault;

    private static bool ParseOr(string? settingValue, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(settingValue))
            return fallback;
        return bool.TryParse(settingValue, out var parsed) ? parsed : fallback;
    }
}
