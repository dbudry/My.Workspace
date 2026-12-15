using System.Globalization;
using My.Shared.Dtos.Crm;

namespace My.Shared.Rules;

/// <summary>One month column of the Report's Close Dates view.</summary>
public sealed record CrmCloseDateBucket(string Label, DateTime Start, IReadOnlyList<CrmReportRowDto> Rows, decimal Total, decimal Forecast);

/// <summary>Groups report rows into last month, this month and next month by closing date.</summary>
public static class CrmCloseDateViewRules
{
    public const string ListView = "list";
    public const string CloseDatesView = "closedates";

    public static string NormalizeView(string? value) => value == CloseDatesView ? CloseDatesView : ListView;

    /// <summary>First day of last month, and last day of next month. The range the Close Dates view loads.</summary>
    public static (DateTime From, DateTime To) Range(DateTime today)
    {
        var thisMonth = new DateTime(today.Year, today.Month, 1);
        return (thisMonth.AddMonths(-1), thisMonth.AddMonths(2).AddDays(-1));
    }

    /// <summary>Most month columns one range can show. A longer range is cut short.</summary>
    public const int MaxMonths = 12;

    /// <summary>Same sort choices as the board, minus the two the report rows carry no data for.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> SortOptions =
        CrmListViewRules.SortOptions
            .Where(option => option.Key is CrmListViewRules.SortCloseDate or CrmListViewRules.SortAmount
                or CrmListViewRules.SortName or CrmListViewRules.SortAccount or CrmListViewRules.SortStage)
            .ToList();

    public static string NormalizeSort(string? value) =>
        SortOptions.Any(option => option.Key == value) ? value! : CrmListViewRules.SortCloseDate;

    /// <summary>First day of the From month, and last day of the To month, cut to <see cref="MaxMonths"/> months.</summary>
    public static (DateTime From, DateTime To) NormalizeRange(DateTime from, DateTime to)
    {
        var start = new DateTime(from.Year, from.Month, 1);
        var end = new DateTime(to.Year, to.Month, 1);
        if (end < start)
            end = start;
        var last = start.AddMonths(MaxMonths - 1);
        if (end > last)
            end = last;
        return (start, end.AddMonths(1).AddDays(-1));
    }

    private static IOrderedEnumerable<CrmReportRowDto> Order(IEnumerable<CrmReportRowDto> rows, string sort, bool descending)
    {
        var key = NormalizeSort(sort);
        IOrderedEnumerable<CrmReportRowDto> ordered = key switch
        {
            CrmListViewRules.SortAmount => Sorted(rows, row => row.Amount ?? 0m, descending),
            CrmListViewRules.SortName => Sorted(rows, row => row.PotentialName, StringComparer.OrdinalIgnoreCase, descending),
            CrmListViewRules.SortAccount => Sorted(rows, row => row.AccountName ?? "", StringComparer.OrdinalIgnoreCase, descending),
            CrmListViewRules.SortStage => Sorted(rows, row => row.StageName, StringComparer.OrdinalIgnoreCase, descending),
            _ => Sorted(rows, row => row.ClosingDate, descending)
        };
        return ordered.ThenBy(row => row.ClosingDate).ThenBy(row => row.PotentialName, StringComparer.OrdinalIgnoreCase);
    }

    private static IOrderedEnumerable<CrmReportRowDto> Sorted<TKey>(
        IEnumerable<CrmReportRowDto> rows, Func<CrmReportRowDto, TKey> by, bool descending) =>
        descending ? rows.OrderByDescending(by) : rows.OrderBy(by);

    private static IOrderedEnumerable<CrmReportRowDto> Sorted<TKey>(
        IEnumerable<CrmReportRowDto> rows, Func<CrmReportRowDto, TKey> by, IComparer<TKey> comparer, bool descending) =>
        descending ? rows.OrderByDescending(by, comparer) : rows.OrderBy(by, comparer);

    /// <summary>One column per month from the From month to the To month, rows sorted inside each.</summary>
    public static IReadOnlyList<CrmCloseDateBucket> Buckets(
        IEnumerable<CrmReportRowDto> rows, DateTime from, DateTime to, string sort, bool descending)
    {
        var (rangeStart, rangeEnd) = NormalizeRange(from, to);
        var starts = new List<DateTime>();
        for (var month = rangeStart; month <= rangeEnd; month = month.AddMonths(1))
            starts.Add(month);
        var dated = rows.Where(row => row.ClosingDate.HasValue).ToList();

        return starts.Select(start =>
        {
            var inMonth = Order(
                    dated.Where(row => row.ClosingDate!.Value.Year == start.Year && row.ClosingDate.Value.Month == start.Month),
                    sort, descending)
                .ToList();
            return new CrmCloseDateBucket(
                start.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                start,
                inMonth,
                inMonth.Sum(row => row.Amount ?? 0m),
                inMonth.Sum(row => row.ExpectedRevenue ?? 0m));
        }).ToList();
    }
}
