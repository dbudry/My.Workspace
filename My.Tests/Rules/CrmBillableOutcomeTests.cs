using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmBillableOutcomeTests
{
    [Theory]
    [InlineData(CrmStageRules.ClosedWon, true)]
    [InlineData(CrmStageRules.Billable, true)]
    [InlineData(CrmStageRules.ClosedLost, false)]
    [InlineData(CrmStageRules.Open, false)]
    [InlineData(null, false)]
    public void Won_like_is_closed_won_or_billable(string? outcome, bool expected) =>
        Assert.Equal(expected, CrmStageRules.IsWonLike(outcome));

    [Fact]
    public void Billable_is_a_closed_outcome_that_stages_can_use()
    {
        Assert.True(CrmStageRules.IsClosed(CrmStageRules.Billable));
        Assert.True(CrmStageRules.TryCanonicalOutcome("billable", out var canonical));
        Assert.Equal(CrmStageRules.Billable, canonical);
        Assert.Contains(CrmStageRules.Billable, CrmStageRules.Outcomes);
    }

    [Fact]
    public void Billable_counts_as_won_in_the_win_rate()
    {
        var potentials = new[]
        {
            Make(CrmStageRules.ClosedWon), Make(CrmStageRules.Billable), Make(CrmStageRules.ClosedLost), Make(CrmStageRules.ClosedLost)
        };

        Assert.Equal(50m, CrmMetricsRules.WinRatePercent(potentials));
    }

    [Fact]
    public void A_billable_potential_keeps_or_takes_a_close_date() =>
        Assert.Equal(new DateTime(2026, 12, 7),
            CrmStageRules.ResolveActualCloseOnMove(CrmStageRules.Billable, null, new DateTime(2026, 12, 7, 9, 0, 0)));

    private static CrmMetricPotential Make(string outcome) =>
        new(outcome, 100m, 100, 100m, null, null, DateTimeOffset.UtcNow, null, false);
}
