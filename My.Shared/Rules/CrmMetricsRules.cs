using System.Globalization;

namespace My.Shared.Rules;

/// <summary>One potential, reduced to what the dashboard numbers need.</summary>
public sealed record CrmMetricPotential(
    string Outcome,
    decimal Amount,
    int Probability,
    DateTime? ExpectedClose,
    DateTime? ActualClose,
    DateTimeOffset CreatedAt,
    DateTime? NextActionDue,
    bool HasNextAction);

public sealed record CrmForecastBucket(string Label, int Count, decimal Total, decimal Weighted);

/// <summary>Dashboard numbers for the CRM. Callers pass non-archived potentials.</summary>
public static class CrmMetricsRules
{
    public const int ForecastMonths = 6;
    public const string PastDue = "Past due";
    public const string Later = "Later";
    public const string NoDate = "No date";

    /// <summary>Won as a share of closed (won plus lost) potentials, as a percent. Null when nothing has closed.</summary>
    public static decimal? WinRatePercent(IEnumerable<CrmMetricPotential> potentials)
    {
        var won = 0;
        var lost = 0;
        foreach (var potential in potentials)
        {
            if (potential.Outcome == CrmStageRules.ClosedWon) won++;
            else if (potential.Outcome == CrmStageRules.ClosedLost) lost++;
        }

        return won + lost == 0 ? null : Math.Round(won * 100m / (won + lost), 1, MidpointRounding.AwayFromZero);
    }

    /// <summary>Average days from creation to actual close, over won potentials that have a close date. Null when none.</summary>
    public static decimal? AverageDaysToClose(IEnumerable<CrmMetricPotential> potentials)
    {
        var days = potentials
            .Where(potential => potential.Outcome == CrmStageRules.ClosedWon && potential.ActualClose.HasValue)
            .Select(potential => Math.Max(0, (potential.ActualClose!.Value.Date - potential.CreatedAt.Date).Days))
            .ToList();
        return days.Count == 0 ? null : Math.Round((decimal)days.Average(), 1, MidpointRounding.AwayFromZero);
    }

    public static int OverdueCount(IEnumerable<CrmMetricPotential> potentials, DateTime today) =>
        potentials.Count(potential =>
            potential.HasNextAction && CrmNextActionRules.IsOverdue(potential.NextActionDue, potential.Outcome, today));

    /// <summary>
    /// Open potentials grouped by forecast close month: Past due (before this month), the next six
    /// months, Later, and No date. Past due, Later and No date show only when something is in them.
    /// Weighted is amount times probability, in currency.
    /// </summary>
    public static IReadOnlyList<CrmForecastBucket> ForecastByMonth(
        IEnumerable<CrmMetricPotential> potentials,
        DateTime today)
    {
        var open = potentials.Where(potential => !CrmStageRules.IsClosed(potential.Outcome)).ToList();
        var firstMonth = new DateTime(today.Year, today.Month, 1);
        var lastMonth = firstMonth.AddMonths(ForecastMonths - 1);

        string Label(DateTime month) => month.ToString("MMM yyyy", CultureInfo.InvariantCulture);

        var groups = open
            .GroupBy(potential =>
            {
                if (!potential.ExpectedClose.HasValue)
                    return NoDate;
                var month = new DateTime(potential.ExpectedClose.Value.Year, potential.ExpectedClose.Value.Month, 1);
                if (month < firstMonth) return PastDue;
                if (month > lastMonth) return Later;
                return Label(month);
            })
            .ToDictionary(group => group.Key, group => group.ToList());

        CrmForecastBucket Bucket(string label)
        {
            groups.TryGetValue(label, out var rows);
            rows ??= [];
            return new CrmForecastBucket(
                label,
                rows.Count,
                rows.Sum(row => row.Amount),
                Math.Round(rows.Sum(row => row.Amount * row.Probability) / 100m, 2, MidpointRounding.AwayFromZero));
        }

        var buckets = new List<CrmForecastBucket>();
        if (groups.ContainsKey(PastDue))
            buckets.Add(Bucket(PastDue));
        for (var i = 0; i < ForecastMonths; i++)
            buckets.Add(Bucket(Label(firstMonth.AddMonths(i))));
        if (groups.ContainsKey(Later))
            buckets.Add(Bucket(Later));
        if (groups.ContainsKey(NoDate))
            buckets.Add(Bucket(NoDate));
        return buckets;
    }
}
