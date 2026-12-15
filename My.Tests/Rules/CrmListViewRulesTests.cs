using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmListViewRulesTests
{
    private static readonly DateTime Today = new(2026, 11, 12);
    private static readonly string[] Order = ["s-new", "s-qual", "s-won"];

    private static PotentialListItemDto Item(
        string name,
        string stage = "s-new",
        string stageName = "New",
        string? ownerId = null,
        string? ownerName = null,
        string? orgId = null,
        string? orgName = null,
        decimal? amount = null,
        DateTime? due = null,
        DateTime? close = null,
        DateTimeOffset? activity = null,
        string outcome = CrmStageRules.Open) => new()
    {
        PotentialId = name,
        Name = name,
        CrmStageId = stage,
        StageName = stageName,
        StageOutcome = outcome,
        OwnerUserId = ownerId,
        OwnerName = ownerName,
        OrganizationId = orgId,
        OrganizationName = orgName,
        AccountName = orgName,
        Amount = amount,
        NextActionDue = due,
        ExpectedCloseDate = close,
        LastActivityAt = activity
    };

    private static string[] Names(IEnumerable<PotentialListItemDto> items) => items.Select(item => item.Name).ToArray();

    [Theory]
    [InlineData(null, CrmListViewRules.SortNextAction)]
    [InlineData("old-name", CrmListViewRules.SortNextAction)]
    [InlineData(CrmListViewRules.SortAmount, CrmListViewRules.SortAmount)]
    public void An_unknown_sort_falls_back_to_next_action(string? saved, string expected) =>
        Assert.Equal(expected, CrmListViewRules.NormalizeSort(saved));

    [Theory]
    [InlineData(null, CrmListViewRules.GroupNone)]
    [InlineData("zzz", CrmListViewRules.GroupNone)]
    [InlineData(CrmListViewRules.GroupOwner, CrmListViewRules.GroupOwner)]
    public void An_unknown_group_falls_back_to_none(string? saved, string expected) =>
        Assert.Equal(expected, CrmListViewRules.NormalizeGroup(saved));

    [Fact]
    public void Group_none_gives_one_untitled_group()
    {
        var items = new[] { Item("a"), Item("b") };

        var groups = CrmListViewRules.Group(items, CrmListViewRules.GroupNone, Order);

        var only = Assert.Single(groups);
        Assert.Equal("", only.Title);
        Assert.Equal(2, only.Items.Count);
    }

    [Fact]
    public void Group_by_account_sorts_titles_and_puts_no_account_last()
    {
        var items = new[] { Item("1"), Item("2", orgName: "Zed"), Item("3", orgName: "Sample Org"), Item("4", orgName: "Sample Org") };

        var groups = CrmListViewRules.Group(items, CrmListViewRules.GroupAccount, Order);

        Assert.Equal(["Sample Org", "Zed", "No account"], groups.Select(group => group.Title).ToArray());
        Assert.Equal(["3", "4"], Names(groups[0].Items));
    }

    [Fact]
    public void Group_by_owner_puts_no_owner_last()
    {
        var items = new[] { Item("1"), Item("2", ownerName: "Sam") };

        var groups = CrmListViewRules.Group(items, CrmListViewRules.GroupOwner, Order);

        Assert.Equal(["Sam", "No owner"], groups.Select(group => group.Title).ToArray());
    }

    [Fact]
    public void Group_by_stage_follows_the_stage_order()
    {
        var items = new[]
        {
            Item("w", stage: "s-won", stageName: "Won"),
            Item("n", stage: "s-new", stageName: "New"),
            Item("q", stage: "s-qual", stageName: "Qualified")
        };

        var groups = CrmListViewRules.Group(items, CrmListViewRules.GroupStage, Order);

        Assert.Equal(["New", "Qualified", "Won"], groups.Select(group => group.Title).ToArray());
    }

    [Fact]
    public void Grouping_keeps_the_incoming_order_inside_each_group()
    {
        var groups = CrmListViewRules.Group(
            [Item("big", orgName: "A", amount: 9m), Item("small", orgName: "A", amount: 1m)],
            CrmListViewRules.GroupAccount,
            Order);

        Assert.Equal(["big", "small"], Names(groups[0].Items));
    }

    private static readonly (string StageId, string Outcome)[] Stages =
    [
        ("lead", CrmStageRules.Open),
        ("won", CrmStageRules.ClosedWon),
        ("lost", CrmStageRules.ClosedLost),
        ("bill", CrmStageRules.Billable)
    ];

    [Fact]
    public void Prefs_normalize_clears_blank_ids_and_bad_choices()
    {
        var prefs = new CrmViewPrefs
        {
            Sort = "x", Group = "y",
            StageIds = [" ", "lead", "lead"], OwnerIds = ["", "u1", "u1"], OrganizationIds = []
        }.Normalize();

        Assert.Equal(CrmListViewRules.SortNextAction, prefs.Sort);
        Assert.Equal(CrmListViewRules.GroupNone, prefs.Group);
        Assert.Equal(["lead"], prefs.StageIds);
        Assert.Equal(["u1"], prefs.OwnerIds);
        Assert.Empty(prefs.OrganizationIds!);
    }

    [Fact]
    public void An_unchecked_stage_menu_stays_empty_and_an_untouched_one_stays_unset()
    {
        Assert.Empty(new CrmViewPrefs { StageIds = [] }.Normalize().StageIds!);
        Assert.Null(new CrmViewPrefs().Normalize().StageIds);
    }

    [Fact]
    public void The_default_stages_leave_out_only_closed_lost() =>
        Assert.Equal(["lead", "won", "bill"], CrmListViewRules.DefaultStageIds(Stages));

    [Fact]
    public void Nothing_saved_gives_the_default_and_an_empty_pick_stays_empty()
    {
        Assert.Equal(["lead", "won", "bill"], CrmListViewRules.ResolveStageIds(null, Stages));
        Assert.Empty(CrmListViewRules.ResolveStageIds([], Stages));
    }

    [Fact]
    public void Saved_stages_that_no_longer_exist_are_dropped_and_all_gone_gives_the_default()
    {
        Assert.Equal(["lost"], CrmListViewRules.ResolveStageIds(["lost", "gone"], Stages));
        Assert.Equal(["lead", "won", "bill"], CrmListViewRules.ResolveStageIds(["gone"], Stages));
    }

    [Fact]
    public void Unchecking_every_box_of_any_menu_means_nothing_matches_never_everything()
    {
        Assert.True(new CrmViewPrefs { OwnerIds = [] }.Normalize().MatchesNothing);
        Assert.True(new CrmViewPrefs { OrganizationIds = [] }.Normalize().MatchesNothing);
        Assert.True(new CrmViewPrefs { StageIds = [] }.Normalize().MatchesNothing);
        Assert.False(new CrmViewPrefs().Normalize().MatchesNothing);
        Assert.False(new CrmViewPrefs { OwnerIds = ["u1"] }.Normalize().MatchesNothing);
    }

    [Fact]
    public void Normalize_keeps_an_empty_pick_empty()
    {
        var prefs = new CrmViewPrefs { OwnerIds = [], OrganizationIds = [] }.Normalize();
        Assert.NotNull(prefs.OwnerIds);
        Assert.Empty(prefs.OwnerIds!);
        Assert.NotNull(prefs.OrganizationIds);
    }

    [Fact]
    public void The_filter_carries_the_picked_stages_owners_and_switches()
    {
        var prefs = new CrmViewPrefs { StageIds = ["lead", "bill"], OwnerIds = ["u1"], OverdueOnly = true, MineOnly = true };

        var filter = prefs.ToFilter(Today);

        Assert.Equal(["lead", "bill"], filter.StageIds);
        Assert.Equal(["u1"], filter.OwnerIds);
        Assert.True(filter.Overdue);
        Assert.True(filter.Mine);
        Assert.Equal(Today, filter.Today);
    }

    [Fact]
    public void The_picked_stages_go_to_the_server()
    {
        var filter = new CrmViewPrefs { StageIds = ["lead", "won"] }.ToFilter(Today);

        Assert.Equal(["lead", "won"], filter.StageIds);
    }

    [Fact]
    public void Choosing_the_sort_in_use_flips_the_direction_and_a_new_field_starts_in_its_natural_direction()
    {
        var prefs = new CrmViewPrefs();

        prefs.SortBy(CrmListViewRules.SortNextAction);
        Assert.True(prefs.SortDescending);
        prefs.SortBy(CrmListViewRules.SortNextAction);
        Assert.False(prefs.SortDescending);

        prefs.SortBy(CrmListViewRules.SortAmount);
        Assert.Equal(CrmListViewRules.SortAmount, prefs.Sort);
        Assert.True(prefs.SortDescending);

        prefs.SortBy(CrmListViewRules.SortName);
        Assert.False(prefs.SortDescending);
    }

    [Fact]
    public void Page_size_is_one_of_the_offered_sizes_and_the_server_caps_it()
    {
        Assert.Equal(CrmPageSizeRules.Default, new CrmViewPrefs { PageSize = 7 }.Normalize().PageSize);
        Assert.Equal(100, new CrmViewPrefs { PageSize = 100 }.Normalize().PageSize);
        Assert.Equal(CrmPageSizeRules.Default, CrmPageSizeRules.Normalize(0));
        Assert.Equal(25, CrmPageSizeRules.Normalize(25));
        Assert.Equal(CrmPageSizeRules.Max, CrmPageSizeRules.Normalize(5000));
    }
}
