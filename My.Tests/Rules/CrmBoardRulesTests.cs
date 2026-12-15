using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmBoardRulesTests
{
    [Fact]
    public void Totals_add_amounts_and_weight_them_by_probability()
    {
        var totals = CrmBoardRules.Totals(
        [
            new PotentialListItemDto { Amount = 1000m, Probability = 50 },
            new PotentialListItemDto { Amount = 2000m, Probability = 25 },
            new PotentialListItemDto { Amount = null, Probability = 90 }
        ]);

        Assert.Equal(3, totals.Count);
        Assert.Equal(3000m, totals.Total);
        Assert.Equal(1000m, totals.Weighted);
    }

    [Fact]
    public void Totals_use_the_stored_forecast_so_a_manual_override_counts_like_it_does_elsewhere()
    {
        var totals = CrmBoardRules.Totals(
        [
            new PotentialListItemDto { Amount = 1000m, Probability = 50, ExpectedRevenue = 120m, ExpectedRevenueIsManual = true },
            new PotentialListItemDto { Amount = 2000m, Probability = 25, ExpectedRevenue = null }
        ]);

        Assert.Equal(620m, totals.Weighted);
    }

    [Fact]
    public void Totals_of_an_empty_column_are_zero() =>
        Assert.Equal(new CrmBoardColumnTotals(0, 0m, 0m), CrmBoardRules.Totals([]));

    [Theory]
    [InlineData("a", "b", true)]
    [InlineData("a", "a", false)]
    [InlineData("a", "", false)]
    [InlineData("a", null, false)]
    [InlineData(null, "b", true)]
    public void A_drop_moves_only_into_a_different_stage(string? from, string? to, bool expected) =>
        Assert.Equal(expected, CrmBoardRules.IsMove(from, to));

    [Theory]
    [InlineData(CrmStageRules.ClosedLost, true)]
    [InlineData(CrmStageRules.ClosedWon, false)]
    [InlineData(CrmStageRules.Open, false)]
    [InlineData(null, false)]
    public void Only_a_lost_stage_asks_for_a_reason(string? outcome, bool expected) =>
        Assert.Equal(expected, CrmBoardRules.NeedsLostReason(outcome));

    [Fact]
    public void Moving_to_a_closed_stage_keeps_an_existing_close_date_or_takes_today()
    {
        var today = new DateTime(2026, 11, 12, 15, 30, 0);
        Assert.Equal(new DateTime(2026, 11, 12), CrmStageRules.ResolveActualCloseOnMove(CrmStageRules.ClosedWon, null, today));
        Assert.Equal(new DateTime(2026, 10, 1), CrmStageRules.ResolveActualCloseOnMove(CrmStageRules.ClosedLost, new DateTime(2026, 10, 1), today));
    }

    [Fact]
    public void Moving_to_an_open_stage_clears_the_close_date() =>
        Assert.Null(CrmStageRules.ResolveActualCloseOnMove(CrmStageRules.Open, new DateTime(2026, 10, 1), new DateTime(2026, 11, 12)));
}
