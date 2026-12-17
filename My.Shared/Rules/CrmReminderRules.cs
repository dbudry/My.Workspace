using System.Text;

namespace My.Shared.Rules;

/// <summary>One open potential whose next action is due or overdue.</summary>
public sealed record CrmReminderItem(
    string PotentialId,
    string Name,
    string? OrganizationName,
    string? NextAction,
    DateTime NextActionDue);

/// <summary>
/// Daily reminder email to potential owners about next actions that are due today or overdue.
/// A CRM Manager turns it on or off. When the setting is missing it is off.
/// </summary>
public static class CrmReminderRules
{
    public const bool DefaultEnabled = false;

    public static bool IsEnabled(string? settingValue)
    {
        if (string.IsNullOrWhiteSpace(settingValue))
            return DefaultEnabled;
        return bool.TryParse(settingValue, out var parsed) && parsed;
    }

    /// <summary>Open potentials with a due date on or before today are included. Closed ones never are.</summary>
    public static bool IsIncluded(DateTime? dueDate, string? stageOutcome, DateTime today) =>
        dueDate.HasValue
        && !CrmStageRules.IsClosed(stageOutcome)
        && dueDate.Value.Date <= today.Date;

    public static bool IsOverdue(CrmReminderItem item, DateTime today) =>
        item.NextActionDue.Date < today.Date;

    public static string Subject(IReadOnlyCollection<CrmReminderItem> items, DateTime today)
    {
        var overdue = items.Count(item => IsOverdue(item, today));
        var count = items.Count;
        var noun = count == 1 ? "next action" : "next actions";
        return overdue == 0
            ? $"CRM: {count} {noun} due today"
            : $"CRM: {count} {noun} due or overdue ({overdue} overdue)";
    }

    public static string PlainText(
        string ownerName,
        IReadOnlyCollection<CrmReminderItem> items,
        DateTime today,
        string baseUrl)
    {
        var root = baseUrl.TrimEnd('/');
        var text = new StringBuilder();
        text.AppendLine($"Hi {ownerName},");
        text.AppendLine();
        text.AppendLine("These potentials you own have a next action that needs attention.");

        AppendGroup(text, "Overdue", items.Where(item => IsOverdue(item, today)), root);
        AppendGroup(text, "Due today", items.Where(item => !IsOverdue(item, today)), root);

        text.AppendLine();
        text.AppendLine("Open the potential to update the next action or move it to another stage.");
        return text.ToString();
    }

    private static void AppendGroup(
        StringBuilder text,
        string title,
        IEnumerable<CrmReminderItem> group,
        string root)
    {
        var rows = group
            .OrderBy(item => item.NextActionDue)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (rows.Count == 0)
            return;

        text.AppendLine();
        text.AppendLine($"{title} ({rows.Count})");
        foreach (var item in rows)
        {
            var account = string.IsNullOrWhiteSpace(item.OrganizationName) ? "" : $" - {item.OrganizationName}";
            var action = string.IsNullOrWhiteSpace(item.NextAction) ? "Next action not described" : item.NextAction;
            text.AppendLine($"- {item.Name}{account}");
            text.AppendLine($"  {action}, due {item.NextActionDue:yyyy-MM-dd}");
            text.AppendLine($"  {root}/crm/potential/{item.PotentialId}");
        }
    }
}
