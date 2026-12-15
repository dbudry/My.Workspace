namespace My.Shared.Rules;

/// <summary>
/// Whether a CRM Manager may override billing readiness. A global Admin switches it on in App Settings, CRM.
/// Turning it off stops new overrides; overrides already set stay in effect until a Manager removes them.
/// </summary>
public static class CrmBillingOverrideRules
{
    public const bool DefaultEnabled = false;

    public static bool IsEnabled(string? settingValue) =>
        bool.TryParse(settingValue, out var enabled) ? enabled : DefaultEnabled;
}
