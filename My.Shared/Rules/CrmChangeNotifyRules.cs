using System.Globalization;

namespace My.Shared.Rules;

/// <summary>
/// Already-resolved display values for one side of a potential edit (stage/owner/organization/
/// contact names, not ids) — kept free of DB access so <see cref="CrmChangeNotifyRules"/> stays
/// pure and testable; the function resolves the names and builds this before diffing.
/// </summary>
public sealed record PotentialChangeSnapshot(
    string Name,
    string? Description,
    string StageName,
    int Probability,
    decimal? Amount,
    decimal? ExpectedRevenue,
    DateTime? ExpectedCloseDate,
    string? NextAction,
    DateTime? NextActionDue,
    string? Source,
    string? LostReason,
    DateTime? ActualCloseDate,
    string? OwnerName,
    string? OrganizationName,
    string? ContactName);

/// <summary>
/// Builds the plain-language list of what changed between two snapshots of a potential, for the
/// "this potential was updated" notification email. Every field counts, not just the ones a
/// manager is most likely to care about — a quiet edit is exactly what a follower or owner would
/// otherwise miss.
/// </summary>
public static class CrmChangeNotifyRules
{
    public static List<(string Field, string OldValue, string NewValue)> BuildChanges(
        PotentialChangeSnapshot before, PotentialChangeSnapshot after)
    {
        var changes = new List<(string Field, string OldValue, string NewValue)>();

        void Add(string field, string? oldValue, string? newValue)
        {
            var o = string.IsNullOrWhiteSpace(oldValue) ? "(none)" : oldValue;
            var n = string.IsNullOrWhiteSpace(newValue) ? "(none)" : newValue;
            if (!string.Equals(o, n, StringComparison.Ordinal))
                changes.Add((field, o, n));
        }

        Add("Name", before.Name, after.Name);
        Add("Description", before.Description, after.Description);
        Add("Stage", before.StageName, after.StageName);
        Add("Probability", FormatPercent(before.Probability), FormatPercent(after.Probability));
        Add("Deal Amount", FormatMoney(before.Amount), FormatMoney(after.Amount));
        Add("Forecast Amount", FormatMoney(before.ExpectedRevenue), FormatMoney(after.ExpectedRevenue));
        Add("Expected Close Date", FormatDate(before.ExpectedCloseDate), FormatDate(after.ExpectedCloseDate));
        Add("Next Action", before.NextAction, after.NextAction);
        Add("Next Action Due", FormatDate(before.NextActionDue), FormatDate(after.NextActionDue));
        Add("Source", before.Source, after.Source);
        Add("Lost Reason", before.LostReason, after.LostReason);
        Add("Actual Close Date", FormatDate(before.ActualCloseDate), FormatDate(after.ActualCloseDate));
        Add("Owner", before.OwnerName, after.OwnerName);
        Add("Organization", before.OrganizationName, after.OrganizationName);
        Add("Contact", before.ContactName, after.ContactName);

        return changes;
    }

    private static string FormatPercent(int value) => $"{value}%";

    private static string FormatMoney(decimal? value) =>
        value.HasValue ? value.Value.ToString("C0", CultureInfo.GetCultureInfo("en-US")) : "(none)";

    private static string FormatDate(DateTime? value) => value.HasValue ? value.Value.ToString("yyyy-MM-dd") : "(none)";

    /// <summary>
    /// Who to notify about a potential edit, as plain booleans the caller resolves to actual
    /// emails: a newly assigned owner always gets their own email regardless of follow/notify
    /// preferences, while the "general" notify (current owner + followers) only includes the
    /// owner when they didn't just make the edit themselves and weren't just notified as the new
    /// owner. The editor never gets emailed about their own edit.
    /// </summary>
    public readonly record struct NotifyRecipientPlan(bool NotifyNewOwner, bool NotifyOwnerInGeneralBatch);

    public static NotifyRecipientPlan BuildRecipientPlan(string editorUserId, string? ownerUserId, string? previousOwnerUserId) =>
        BuildRecipientPlan(editorUserId, ownerUserId,
            ownerChanged: !string.Equals(previousOwnerUserId, ownerUserId, StringComparison.Ordinal));

    /// <summary>Same as the 3-id overload, but for a caller that already knows whether the owner
    /// changed (e.g. it used that fact to decide whether to look up owner names) - takes the bool
    /// instead of recomputing it from the raw ids.</summary>
    public static NotifyRecipientPlan BuildRecipientPlan(string editorUserId, string? ownerUserId, bool ownerChanged)
    {
        var hasOwner = !string.IsNullOrEmpty(ownerUserId);
        var ownerIsEditor = string.Equals(ownerUserId, editorUserId, StringComparison.Ordinal);
        return new NotifyRecipientPlan(
            NotifyNewOwner: hasOwner && ownerChanged && !ownerIsEditor,
            NotifyOwnerInGeneralBatch: hasOwner && !ownerChanged && !ownerIsEditor);
    }
}
