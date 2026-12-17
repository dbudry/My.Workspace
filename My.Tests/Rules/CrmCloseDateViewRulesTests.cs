using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmCloseDateViewRulesTests
{
    private static CrmReportRowDto Row(string name, DateTime? close, decimal? amount = null, decimal? forecast = null) =>
        new() { PotentialName = name, ClosingDate = close, Amount = amount, ExpectedRevenue = forecast };

    [Fact]
    public void Range_runs_from_the_first_of_last_month_to_the_end_of_next_month() =>
        Assert.Equal((new DateTime(2026, 11, 1), new DateTime(2027, 1, 31)), CrmCloseDateViewRules.Range(new DateTime(2026, 12, 7)));

    [Fact]
    public void Range_crosses_the_year_in_january() =>
        Assert.Equal((new DateTime(2026, 12, 1), new DateTime(2027, 2, 28)), CrmCloseDateViewRules.Range(new DateTime(2027, 1, 15)));

    [Fact]
    public void Rows_land_in_last_this_and_next_month_sorted_by_date_with_totals()
    {
        var buckets = CrmCloseDateViewRules.Buckets(
        [
            Row("c", new DateTime(2026, 12, 20), 100m, 50m),
            Row("a", new DateTime(2026, 12, 2), 200m, 20m),
            Row("last", new DateTime(2026, 11, 30), 10m, 1m),
            Row("next", new DateTime(2027, 1, 1), 5m, 5m),
            Row("far", new DateTime(2027, 2, 1), 999m, 999m),
            Row("none", null, 999m, 999m)
        ], new DateTime(2026, 11, 1), new DateTime(2027, 1, 31), CrmListViewRules.SortCloseDate, false);

        Assert.Equal(["November 2026", "December 2026", "January 2027"], buckets.Select(b => b.Label));
        Assert.Equal(["last"], buckets[0].Rows.Select(r => r.PotentialName));
        Assert.Equal(["a", "c"], buckets[1].Rows.Select(r => r.PotentialName));
        Assert.Equal(300m, buckets[1].Total);
        Assert.Equal(70m, buckets[1].Forecast);
        Assert.Equal(["next"], buckets[2].Rows.Select(r => r.PotentialName));
    }

    [Fact]
    public void A_custom_range_makes_one_column_per_month_and_snaps_to_whole_months()
    {
        var buckets = CrmCloseDateViewRules.Buckets(
            [Row("q1", new DateTime(2027, 3, 31)), Row("early", new DateTime(2027, 1, 2))],
            new DateTime(2027, 1, 20), new DateTime(2027, 3, 5), CrmListViewRules.SortCloseDate, false);

        Assert.Equal(["January 2027", "February 2027", "March 2027"], buckets.Select(b => b.Label));
        Assert.Equal(["early"], buckets[0].Rows.Select(r => r.PotentialName));
        Assert.Equal(["q1"], buckets[2].Rows.Select(r => r.PotentialName));
    }

    [Fact]
    public void A_range_is_cut_to_twelve_months_and_never_runs_backwards()
    {
        Assert.Equal((new DateTime(2027, 1, 1), new DateTime(2027, 12, 31)),
            CrmCloseDateViewRules.NormalizeRange(new DateTime(2027, 1, 15), new DateTime(2030, 6, 1)));
        Assert.Equal((new DateTime(2027, 5, 1), new DateTime(2027, 5, 31)),
            CrmCloseDateViewRules.NormalizeRange(new DateTime(2027, 5, 20), new DateTime(2027, 2, 1)));
    }

    [Fact]
    public void Rows_sort_by_the_chosen_field_and_flip_when_descending()
    {
        CrmReportRowDto[] rows =
        [
            new() { PotentialName = "b", AccountName = "Zed", StageName = "Lead", Amount = 10m, ClosingDate = new DateTime(2026, 12, 1) },
            new() { PotentialName = "a", AccountName = "Amy", StageName = "Won", Amount = 30m, ClosingDate = new DateTime(2026, 12, 9) },
            new() { PotentialName = "c", AccountName = "Max", StageName = "Bid", Amount = 20m, ClosingDate = new DateTime(2026, 12, 5) }
        ];
        var month = new DateTime(2026, 12, 1);

        List<string> Names(string sort, bool desc) =>
            CrmCloseDateViewRules.Buckets(rows, month, month, sort, desc)[0].Rows.Select(r => r.PotentialName).ToList();

        Assert.Equal(["b", "c", "a"], Names(CrmListViewRules.SortCloseDate, false));
        Assert.Equal(["a", "c", "b"], Names(CrmListViewRules.SortCloseDate, true));
        Assert.Equal(["a", "c", "b"], Names(CrmListViewRules.SortAmount, true));
        Assert.Equal(["a", "b", "c"], Names(CrmListViewRules.SortName, false));
        Assert.Equal(["a", "c", "b"], Names(CrmListViewRules.SortAccount, false));
        Assert.Equal(["c", "b", "a"], Names(CrmListViewRules.SortStage, false));
    }

    [Theory]
    [InlineData(null, CrmListViewRules.SortCloseDate)]
    [InlineData(CrmListViewRules.SortNextAction, CrmListViewRules.SortCloseDate)]
    [InlineData(CrmListViewRules.SortActivity, CrmListViewRules.SortCloseDate)]
    [InlineData(CrmListViewRules.SortAmount, CrmListViewRules.SortAmount)]
    public void An_unusable_saved_sort_falls_back_to_forecast_close(string? saved, string expected) =>
        Assert.Equal(expected, CrmCloseDateViewRules.NormalizeSort(saved));

    [Theory]
    [InlineData(null, CrmCloseDateViewRules.ListView)]
    [InlineData("zzz", CrmCloseDateViewRules.ListView)]
    [InlineData(CrmCloseDateViewRules.CloseDatesView, CrmCloseDateViewRules.CloseDatesView)]
    public void An_unknown_saved_view_falls_back_to_the_list(string? saved, string expected) =>
        Assert.Equal(expected, CrmCloseDateViewRules.NormalizeView(saved));
}
