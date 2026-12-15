namespace My.Shared.Rules;

/// <summary>
/// An open potential goes stale when nothing has happened on it for a set number of days.
/// Activity is the newest of: the last edit, a status, a discussion post, or an attachment.
/// A CRM Manager sets the number of days in CRM Settings. The default is 14.
/// </summary>
public static class CrmStaleRules
{
    public const int DefaultDays = 14;
    public const int MinDays = 1;
    public const int MaxDays = 365;

    /// <summary>Reads the saved setting. A missing, invalid or out-of-range value gives the default.</summary>
    public static int ParseDays(string? settingValue) =>
        int.TryParse(settingValue, out var days) && days >= MinDays && days <= MaxDays
            ? days
            : DefaultDays;

    public static DateTimeOffset? LastActivity(params DateTimeOffset?[] times)
    {
        var present = times.Where(time => time.HasValue).Select(time => time!.Value).ToList();
        return present.Count == 0 ? null : present.Max();
    }

    public static DateTimeOffset Cutoff(DateTimeOffset now, int staleDays = DefaultDays) =>
        now.AddDays(-staleDays);

    /// <summary>A stage's own override, or the module default when it has none.</summary>
    public static int EffectiveStaleDays(int? stageOverride, int moduleDefaultDays) =>
        stageOverride ?? moduleDefaultDays;

    public static bool IsStale(
        DateTimeOffset? lastActivity,
        string? stageOutcome,
        DateTimeOffset now,
        int staleDays = DefaultDays) =>
        lastActivity.HasValue
        && !CrmStageRules.IsClosed(stageOutcome)
        && lastActivity.Value < Cutoff(now, staleDays);
}
