using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmActivityRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Merges_all_sources_newest_first()
    {
        var items = CrmActivityRules.Build(
            T0,
            "Devon",
            [new PotentialStageChangeDto { FromStageName = "Lead", ToStageName = "Qualified", ChangedAt = T0.AddDays(1), ChangedByName = "Casey" }],
            [new PotentialStatusDto { StageName = "Qualified", Body = "Call went well", CreatedAt = T0.AddDays(2), CreatedByName = "Casey" }],
            [new CrmDiscussionDto { StageName = "Qualified", Message = "Send quote", CreatedAt = T0.AddDays(3), AuthorName = "Jordan" }],
            [new CrmAttachmentDto { OriginalFileName = "quote.pdf", StageName = "Qualified", UploadedAt = T0.AddDays(4), UploadedByName = "Avery" }]);

        Assert.Equal(
            [CrmActivityRules.Attachment, CrmActivityRules.Discussion, CrmActivityRules.Status, CrmActivityRules.StageChange, CrmActivityRules.Created],
            items.Select(item => item.Kind).ToArray());
        Assert.Equal("Moved from Lead to Qualified", items[3].Summary);
        Assert.Equal("Casey", items[3].By);
        Assert.Equal("Attached quote.pdf (Qualified)", items[0].Summary);
    }

    [Fact]
    public void A_move_with_no_previous_stage_reads_moved_to() =>
        Assert.Equal("Moved to Lead", CrmActivityRules.Build(
            null, null,
            [new PotentialStageChangeDto { ToStageName = "Lead", ChangedAt = T0 }],
            [], [], []).Single().Summary);

    [Fact]
    public void No_history_and_no_created_time_gives_an_empty_list() =>
        Assert.Empty(CrmActivityRules.Build(null, null, [], [], [], []));

    [Fact]
    public void Long_status_text_is_kept_whole()
    {
        var body = "line one\nline two " + new string('x', 300);
        var item = Assert.Single(CrmActivityRules.Build(null, null, [], [new PotentialStatusDto
        {
            StageName = "Closed Won", Body = body, CreatedAt = DateTimeOffset.UtcNow
        }], [], []));
        Assert.EndsWith(body, item.Summary);
        Assert.DoesNotContain("…", item.Summary);
    }
}

public class CrmMetricsRulesTests
{
    private static readonly DateTime Today = new(2026, 11, 12);
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    private static CrmMetricPotential Make(
        string outcome = CrmStageRules.Open,
        decimal amount = 1000m,
        int probability = 50,
        decimal? expectedRevenue = null,
        DateTime? expectedClose = null,
        DateTime? actualClose = null,
        DateTimeOffset? createdAt = null,
        DateTime? nextActionDue = null,
        bool hasNextAction = false) =>
        new(outcome, amount, probability, expectedRevenue ?? CrmStageRules.ExpectedRevenue(amount, probability),
            expectedClose, actualClose, createdAt ?? Now.AddDays(-30), nextActionDue, hasNextAction);

    [Fact]
    public void Win_rate_is_won_over_closed()
    {
        var rows = new[]
        {
            Make(CrmStageRules.ClosedWon), Make(CrmStageRules.ClosedWon), Make(CrmStageRules.ClosedLost),
            Make(CrmStageRules.Open)
        };
        Assert.Equal(66.7m, CrmMetricsRules.WinRatePercent(rows));
    }

    [Fact]
    public void Win_rate_is_null_until_something_closes() =>
        Assert.Null(CrmMetricsRules.WinRatePercent([Make(), Make()]));

    [Fact]
    public void Days_to_close_averages_won_potentials_with_a_close_date()
    {
        var created = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var rows = new[]
        {
            Make(CrmStageRules.ClosedWon, createdAt: created, actualClose: new DateTime(2026, 10, 11)),
            Make(CrmStageRules.ClosedWon, createdAt: created, actualClose: new DateTime(2026, 10, 21)),
            Make(CrmStageRules.ClosedWon),
            Make(CrmStageRules.ClosedLost, actualClose: new DateTime(2026, 11, 1))
        };
        Assert.Equal(15m, CrmMetricsRules.AverageDaysToClose(rows));
    }

    [Fact]
    public void Days_to_close_is_null_with_no_won_potentials() =>
        Assert.Null(CrmMetricsRules.AverageDaysToClose([Make(), Make(CrmStageRules.ClosedLost, actualClose: Today)]));

    [Fact]
    public void Overdue_counts_open_potentials_with_a_past_due_next_action()
    {
        var rows = new[]
        {
            Make(hasNextAction: true, nextActionDue: Today.AddDays(-1)),
            Make(hasNextAction: true, nextActionDue: Today),
            Make(hasNextAction: false, nextActionDue: Today.AddDays(-5)),
            Make(CrmStageRules.ClosedWon, hasNextAction: true, nextActionDue: Today.AddDays(-5))
        };
        Assert.Equal(1, CrmMetricsRules.OverdueCount(rows, Today));
    }

    [Fact]
    public void Forecast_has_six_months_and_extra_buckets_only_when_used()
    {
        var buckets = CrmMetricsRules.ForecastByMonth([], Today);
        Assert.Equal(CrmMetricsRules.ForecastMonths, buckets.Count);
        Assert.Equal("Nov 2026", buckets[0].Label);
        Assert.Equal("Apr 2027", buckets[^1].Label);
        Assert.All(buckets, bucket => Assert.Equal(0, bucket.Count));
    }

    [Fact]
    public void Forecast_groups_open_potentials_by_close_month_and_weights_them()
    {
        var rows = new[]
        {
            Make(amount: 1000m, probability: 50, expectedClose: new DateTime(2026, 11, 30)),
            Make(amount: 2000m, probability: 25, expectedClose: new DateTime(2026, 11, 2)),
            Make(amount: 400m, probability: 100, expectedClose: new DateTime(2027, 1, 15)),
            Make(amount: 900m, probability: 10, expectedClose: new DateTime(2026, 10, 31)),
            Make(amount: 700m, probability: 10, expectedClose: new DateTime(2027, 9, 1)),
            Make(amount: 100m, probability: 10, expectedClose: null),
            Make(CrmStageRules.ClosedWon, amount: 5000m, expectedClose: new DateTime(2026, 11, 5))
        };

        var buckets = CrmMetricsRules.ForecastByMonth(rows, Today).ToDictionary(bucket => bucket.Label);
        Assert.Equal(2, buckets["Nov 2026"].Count);
        Assert.Equal(3000m, buckets["Nov 2026"].Total);
        Assert.Equal(1000m, buckets["Nov 2026"].Weighted);
        Assert.Equal(400m, buckets["Jan 2027"].Weighted);
        Assert.Equal(1, buckets[CrmMetricsRules.PastDue].Count);
        Assert.Equal(1, buckets[CrmMetricsRules.Later].Count);
        Assert.Equal(1, buckets[CrmMetricsRules.NoDate].Count);
    }

    [Fact]
    public void Forecast_lists_past_due_first_and_no_date_last()
    {
        var rows = new[]
        {
            Make(expectedClose: new DateTime(2026, 1, 1)),
            Make(expectedClose: null)
        };
        var labels = CrmMetricsRules.ForecastByMonth(rows, Today).Select(bucket => bucket.Label).ToList();
        Assert.Equal(CrmMetricsRules.PastDue, labels[0]);
        Assert.Equal(CrmMetricsRules.NoDate, labels[^1]);
    }
}
