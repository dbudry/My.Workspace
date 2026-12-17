namespace My.Shared.Rules;

/// <summary>
/// Expected Revenue is its own stored, directly-editable field. When the module's
/// Auto-Calculate setting is on and a person has not yet typed into the field by hand,
/// it keeps itself in sync with Amount x Probability. Typing into it directly takes
/// over and stops the auto-sync for that potential, regardless of the module setting.
/// </summary>
public static class CrmExpectedRevenueRules
{
    public static bool ShouldAutoCalculate(bool moduleAutoCalculateEnabled, bool fieldIsManual) =>
        moduleAutoCalculateEnabled && !fieldIsManual;
}
