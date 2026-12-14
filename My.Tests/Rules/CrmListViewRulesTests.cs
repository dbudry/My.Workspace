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
    public void Prefs_normalize_clears_blank_ids_and_bad_choices()
    {
        var prefs = new CrmViewPrefs { Sort = "x", Group = "y", StageId = " ", OwnerId = "", OrganizationId = "  " }.Normalize();

        Assert.Equal(CrmListViewRules.SortNextAction, prefs.Sort);
        Assert.Equal(CrmListViewRules.GroupNone, prefs.Group);
        Assert.Null(prefs.StageId);
        Assert.Null(prefs.OwnerId);
        Assert.Null(prefs.OrganizationId);
    }

    [Fact]
    public void Filter_by_owner_keeps_only_that_owner()
    {
        var items = new[] { Item("a", ownerId: "u1"), Item("b", ownerId: "u2"), Item("c") };

        var result = CrmListViewRules.Filter(items, new CrmViewPrefs { OwnerId = "u1" }, Today);

        Assert.Equal(["a"], Names(result));
    }

    [Fact]
    public void Filter_by_no_owner_keeps_unowned()
    {
        var items = new[] { Item("a", ownerId: "u1"), Item("c"), Item("d", ownerId: "") };

        var result = CrmListViewRules.Filter(items, new CrmViewPrefs { OwnerId = CrmListViewRules.NoOwner }, Today);

        Assert.Equal(["c", "d"], Names(result));
    }

    [Fact]
    public void Filter_by_account_keeps_only_that_account()
    {
        var items = new[] { Item("a", orgId: "o1"), Item("b", orgId: "o2") };

        var result = CrmListViewRules.Filter(items, new CrmViewPrefs { OrganizationId = "o2" }, Today);

        Assert.Equal(["b"], Names(result));
    }

    [Fact]
    public void Filter_overdue_keeps_open_potentials_past_due_only()
    {
        var items = new[]
        {
            Item("late", due: new DateTime(2026, 11, 1)),
            Item("today", due: Today),
            Item("none"),
            Item("closed", due: new DateTime(2026, 11, 1), outcome: CrmStageRules.ClosedWon)
        };

        var result = CrmListViewRules.Filter(items, new CrmViewPrefs { OverdueOnly = true }, Today);

        Assert.Equal(["late"], Names(result));
    }

    [Fact]
    public void Filter_with_no_choices_keeps_everything()
    {
        var items = new[] { Item("a"), Item("b", ownerId: "u1") };
        Assert.Equal(2, CrmListViewRules.Filter(items, new CrmViewPrefs(), Today).Count);
    }

    [Fact]
    public void Sort_by_next_action_puts_earliest_first_and_missing_last()
    {
        var items = new[]
        {
            Item("none"),
            Item("later", due: new DateTime(2026, 12, 1)),
            Item("soon", due: new DateTime(2026, 11, 13))
        };

        Assert.Equal(["soon", "later", "none"], Names(CrmListViewRules.Sort(items, CrmListViewRules.SortNextAction, Order)));
    }

    [Fact]
    public void Sort_by_close_date_puts_earliest_first_and_missing_last()
    {
        var items = new[] { Item("none"), Item("b", close: new DateTime(2027, 1, 1)), Item("a", close: new DateTime(2026, 12, 1)) };

        Assert.Equal(["a", "b", "none"], Names(CrmListViewRules.Sort(items, CrmListViewRules.SortCloseDate, Order)));
    }

    [Fact]
    public void Sort_by_amount_puts_largest_first_and_missing_last()
    {
        var items = new[] { Item("none"), Item("small", amount: 10m), Item("big", amount: 500m) };

        Assert.Equal(["big", "small", "none"], Names(CrmListViewRules.Sort(items, CrmListViewRules.SortAmount, Order)));
    }

    [Fact]
    public void Sort_by_activity_puts_newest_first_and_missing_last()
    {
        var now = new DateTimeOffset(2026, 11, 12, 0, 0, 0, TimeSpan.Zero);
        var items = new[] { Item("none"), Item("old", activity: now.AddDays(-30)), Item("new", activity: now) };

        Assert.Equal(["new", "old", "none"], Names(CrmListViewRules.Sort(items, CrmListViewRules.SortActivity, Order)));
    }

    [Fact]
    public void Sort_by_name_ignores_case()
    {
        var items = new[] { Item("beta"), Item("Alpha"), Item("gamma") };

        Assert.Equal(["Alpha", "beta", "gamma"], Names(CrmListViewRules.Sort(items, CrmListViewRules.SortName, Order)));
    }

    [Fact]
    public void Sort_by_account_puts_unassigned_last()
    {
        var items = new[] { Item("x"), Item("b", orgName: "Zed"), Item("a", orgName: "Sample Org") };

        Assert.Equal(["a", "b", "x"], Names(CrmListViewRules.Sort(items, CrmListViewRules.SortAccount, Order)));
    }

    [Fact]
    public void Sort_by_stage_follows_the_stage_order()
    {
        var items = new[] { Item("w", stage: "s-won"), Item("n", stage: "s-new"), Item("q", stage: "s-qual") };

        Assert.Equal(["n", "q", "w"], Names(CrmListViewRules.Sort(items, CrmListViewRules.SortStage, Order)));
    }

    [Fact]
    public void Sort_ties_break_by_name()
    {
        var items = new[] { Item("b", amount: 5m), Item("a", amount: 5m) };

        Assert.Equal(["a", "b"], Names(CrmListViewRules.Sort(items, CrmListViewRules.SortAmount, Order)));
    }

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
    public void Grouping_keeps_the_sort_order_inside_each_group()
    {
        var sorted = CrmListViewRules.Sort(
            new[] { Item("small", orgName: "A", amount: 1m), Item("big", orgName: "A", amount: 9m) },
            CrmListViewRules.SortAmount,
            Order);

        var groups = CrmListViewRules.Group(sorted, CrmListViewRules.GroupAccount, Order);

        Assert.Equal(["big", "small"], Names(groups[0].Items));
    }

    [Fact]
    public void Choices_keep_the_picked_owner_when_a_switch_narrows_the_result()
    {
        var known = new Dictionary<string, string>();
        var all = new[] { new KeyValuePair<string, string>("u1", "Ann"), new KeyValuePair<string, string>("u2", "Bo") };
        CrmListViewRules.BuildChoices(all, known, "u2");

        // Stale only returns Ann's potentials alone. Bo stays because Bo is the picked owner.
        var narrowed = CrmListViewRules.BuildChoices([all[0]], known, "u2");
        Assert.Equal(["u1", "u2"], narrowed.Select(pair => pair.Key));

        // Nobody picked: only owners in the result show.
        var unpicked = CrmListViewRules.BuildChoices([all[0]], known, null);
        Assert.Equal(["u1"], unpicked.Select(pair => pair.Key));
    }

    [Fact]
    public void Choices_without_a_known_name_for_the_picked_id_stay_out()
    {
        var narrowed = CrmListViewRules.BuildChoices([], new Dictionary<string, string>(), "never-seen");
        Assert.Empty(narrowed);
    }
}
