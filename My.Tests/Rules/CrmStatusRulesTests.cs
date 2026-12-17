using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmStatusRulesTests
{
    private static PotentialStatusDto Status(string body, string stage, string stageName, string date, string? by = null, int minute = 0) => new()
    {
        Body = body,
        CrmStageId = stage,
        StageName = stageName,
        StatusDate = DateTime.Parse(date),
        CreatedByName = by,
        CreatedAt = new DateTimeOffset(2026, 1, 1, 0, minute, 0, TimeSpan.Zero)
    };

    private static readonly PotentialStatusDto[] All =
    [
        Status("old lead note", "lead", "Lead", "2026-01-05"),
        Status("proposal sent", "prop", "Proposal", "2026-03-01", "Ann"),
        Status("call back", "lead", "Lead", "2026-03-01", "Bo", minute: 5)
    ];

    [Fact]
    public void Statuses_from_every_stage_come_newest_first_with_the_later_entry_first_on_a_tie() =>
        Assert.Equal(["call back", "proposal sent", "old lead note"], CrmStatusRules.Filter(All, null, null).Select(s => s.Body));

    [Fact]
    public void A_stage_filter_keeps_only_that_stage() =>
        Assert.Equal(["call back", "old lead note"], CrmStatusRules.Filter(All, "lead", null).Select(s => s.Body));

    [Fact]
    public void Search_matches_the_text_or_the_author_ignoring_case() =>
        Assert.Equal(["proposal sent"], CrmStatusRules.Filter(All, null, "ANN").Select(s => s.Body));

    [Fact]
    public void Stage_counts_list_each_stage_once_with_its_total()
    {
        var counts = CrmStatusRules.StageCounts(All);

        Assert.Equal(2, counts.Single(c => c.StageId == "lead").Count);
        Assert.Equal(1, counts.Single(c => c.StageId == "prop").Count);
        Assert.Equal(2, counts.Count);
    }

    [Fact]
    public void Newest_first_groups_run_latest_stage_first_and_each_group_runs_newest_first()
    {
        var groups = CrmStatusRules.GroupByStage(All, ["lead", "prop"], newestFirst: true);

        Assert.Equal(["prop", "lead"], groups.Select(g => g.StageId));
        Assert.Equal(["call back", "old lead note"], groups[1].Items.Select(s => s.Body));
    }

    [Fact]
    public void Oldest_first_groups_follow_pipeline_order_and_each_group_runs_oldest_first()
    {
        var groups = CrmStatusRules.GroupByStage(All, ["lead", "prop"], newestFirst: false);

        Assert.Equal(["lead", "prop"], groups.Select(g => g.StageId));
        Assert.Equal(["old lead note", "call back"], groups[0].Items.Select(s => s.Body));
    }

    [Fact]
    public void Stages_missing_from_the_pipeline_group_last_in_both_orders()
    {
        Assert.Equal("lead", CrmStatusRules.GroupByStage(All, ["prop"], true).Last().StageId);
        Assert.Equal("lead", CrmStatusRules.GroupByStage(All, ["prop"], false).Last().StageId);
    }
}
