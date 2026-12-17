using My.DAL.Models;
using My.Functions;
using Xunit;

namespace My.Tests.Rules;

/// <summary>The closing-range and stage-list filters shared by the CRM list, board and report queries.</summary>
public class CrmListQueryFilterTests
{
    private static Potential P(string name, string stage, DateTime? expected, DateTime? actual = null) => new()
    {
        Name = name,
        CrmStageId = stage,
        ExpectedCloseDate = expected,
        ActualCloseDate = actual
    };

    private static readonly List<Potential> Rows =
    [
        P("a", "s1", new DateTime(2026, 12, 1)),
        P("b", "s2", new DateTime(2026, 12, 31)),
        P("c", "s1", new DateTime(2027, 1, 1)),
        P("d", "s3", null),
        P("e", "s1", new DateTime(2027, 3, 1), actual: new DateTime(2026, 12, 15))
    ];

    private static string[] Names(IQueryable<Potential> rows) => rows.Select(p => p.Name).OrderBy(n => n).ToArray();

    [Fact]
    public void Range_includes_both_end_days()
    {
        var result = CrmFunctions.ApplyClosingRange(Rows.AsQueryable(), new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        Assert.Equal(["a", "b", "e"], Names(result));
    }

    [Fact]
    public void Actual_close_wins_over_forecast_close()
    {
        var result = CrmFunctions.ApplyClosingRange(Rows.AsQueryable(), new DateTime(2027, 3, 1), null);
        Assert.Empty(result);
    }

    [Fact]
    public void Open_ended_range_drops_rows_without_a_closing_date()
    {
        Assert.DoesNotContain("d", Names(CrmFunctions.ApplyClosingRange(Rows.AsQueryable(), new DateTime(2000, 1, 1), null)));
        Assert.DoesNotContain("d", Names(CrmFunctions.ApplyClosingRange(Rows.AsQueryable(), null, new DateTime(2100, 1, 1))));
    }

    [Fact]
    public void No_range_keeps_every_row()
    {
        Assert.Equal(5, CrmFunctions.ApplyClosingRange(Rows.AsQueryable(), null, null).Count());
    }

    [Fact]
    public void Stage_list_keeps_only_listed_stages()
    {
        var result = CrmFunctions.ApplyStageIds(Rows.AsQueryable(), ["s1", "s2"]);
        Assert.Equal(["a", "b", "c", "e"], Names(result));
    }

    [Fact]
    public void Null_or_empty_stage_list_is_no_filter()
    {
        Assert.Equal(5, CrmFunctions.ApplyStageIds(Rows.AsQueryable(), null).Count());
        Assert.Equal(5, CrmFunctions.ApplyStageIds(Rows.AsQueryable(), []).Count());
    }

    [Fact]
    public void Report_sort_defaults_to_closing_date_oldest_first_with_undated_last()
    {
        var names = CrmFunctions.ApplyReportSort(Rows.AsQueryable(), null, false).Select(p => p.Name).ToArray();
        Assert.Equal(["a", "e", "b", "c", "d"], names);
        Assert.Equal(names, CrmFunctions.ApplyReportSort(Rows.AsQueryable(), "bogus", false).Select(p => p.Name).ToArray());
    }

    [Fact]
    public void Report_sort_by_closing_date_descending_keeps_undated_last()
    {
        var names = CrmFunctions.ApplyReportSort(Rows.AsQueryable(), "closingDate", true).Select(p => p.Name).ToArray();
        Assert.Equal(["c", "b", "e", "a", "d"], names);
    }

    [Fact]
    public void Report_sort_by_potential_flips_with_the_direction()
    {
        Assert.Equal(["a", "b", "c", "d", "e"], CrmFunctions.ApplyReportSort(Rows.AsQueryable(), "potential", false).Select(p => p.Name).ToArray());
        Assert.Equal(["e", "d", "c", "b", "a"], CrmFunctions.ApplyReportSort(Rows.AsQueryable(), "potential", true).Select(p => p.Name).ToArray());
    }
}
