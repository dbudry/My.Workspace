using System.Globalization;
using System.Text;
using My.Shared.Dtos.Crm;

namespace My.Shared.Rules;

/// <summary>Builds the CSV file for the potentials the CRM list is showing.</summary>
public static class CrmCsvRules
{
    public static readonly IReadOnlyList<string> Headers =
    [
        "Potential", "Account", "Contact", "Owner", "Stage", "Probability %", "Deal Amount", "Forecast Amount",
        "Forecast close", "Next action", "Next action due", "Overdue", "Stale",
        "Source", "Lost reason", "Last activity", "Archived"
    ];

    public static readonly IReadOnlyList<string> ReportHeaders =
    [
        "Account", "Potential", "Description", "Stage", "Probability %", "Deal Amount", "Forecast Amount",
        "Closing date", "Status", "Overdue", "Stale"
    ];

    public static string FileName(DateTime today) => $"crm-potentials-{today:yyyy-MM-dd}.csv";

    public static string ReportFileName(DateTime today, string extension = "csv") => $"crm-report-{today:yyyy-MM-dd}.{extension}";

    public static string Build(
        IEnumerable<PotentialListItemDto> items,
        DateTime today,
        DateTimeOffset now,
        Func<string, int> staleDaysForStage)
    {
        var text = new StringBuilder();
        text.Append(string.Join(",", Headers.Select(Escape))).Append("\r\n");
        foreach (var item in items)
        {
            var overdue = CrmNextActionRules.IsOverdue(item.NextActionDue, item.StageOutcome, today);
            var stale = CrmStaleRules.IsStale(item.LastActivityAt, item.StageOutcome, now, staleDaysForStage(item.CrmStageId));
            var cells = new[]
            {
                item.Name,
                item.AccountName,
                item.ContactName,
                item.OwnerName,
                item.StageName,
                item.Probability.ToString(CultureInfo.InvariantCulture),
                item.Amount?.ToString("0.00", CultureInfo.InvariantCulture),
                item.ExpectedRevenue?.ToString("0.00", CultureInfo.InvariantCulture),
                item.ExpectedCloseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                item.NextAction,
                item.NextActionDue?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                overdue ? "Yes" : "No",
                stale ? "Yes" : "No",
                item.Source,
                item.LostReason,
                item.LastActivityAt?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                item.IsArchived ? "Yes" : "No"
            };
            text.Append(string.Join(",", cells.Select(Escape))).Append("\r\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// One report row's values, in <see cref="ReportHeaders"/> order. Shared by the CSV builder
    /// below and by the server's Excel/PDF report export, so the column set only lives in one place.
    /// </summary>
    public static string?[] ReportCells(CrmReportRowDto item) =>
    [
        item.AccountName,
        item.PotentialName,
        item.Description,
        item.StageName,
        item.Probability.ToString(CultureInfo.InvariantCulture),
        item.Amount?.ToString("0.00", CultureInfo.InvariantCulture),
        item.ExpectedRevenue?.ToString("0.00", CultureInfo.InvariantCulture),
        item.ClosingDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        item.Status,
        item.Overdue ? "Yes" : "No",
        item.Stale ? "Yes" : "No"
    ];

    /// <summary>Builds the CSV file for the potentials the CRM Report grid is showing.</summary>
    public static string BuildReport(IEnumerable<CrmReportRowDto> items)
    {
        var text = new StringBuilder();
        text.Append(string.Join(",", ReportHeaders.Select(Escape))).Append("\r\n");
        foreach (var item in items)
            text.Append(string.Join(",", ReportCells(item).Select(Escape))).Append("\r\n");

        return text.ToString();
    }

    /// <summary>
    /// Quotes a cell when needed. A cell that starts with a formula character gets a leading
    /// apostrophe so a spreadsheet shows it as text instead of running it.
    /// </summary>
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var cell = value;
        if (cell[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            cell = "'" + cell;

        return cell.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + cell.Replace("\"", "\"\"") + "\""
            : cell;
    }
}
