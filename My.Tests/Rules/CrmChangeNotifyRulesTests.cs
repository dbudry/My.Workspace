using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmChangeNotifyRulesTests
{
    private static PotentialChangeSnapshot Base() => new(
        Name: "Sample Deal",
        Description: "Initial scope",
        StageName: "Qualified",
        Probability: 25,
        Amount: 10000m,
        ExpectedRevenue: 2500m,
        ExpectedCloseDate: new DateTime(2026, 3, 1),
        NextAction: "Send proposal",
        NextActionDue: new DateTime(2026, 2, 1),
        Source: "Referral",
        LostReason: null,
        ActualCloseDate: null,
        OwnerName: "Derrick Sample",
        OrganizationName: "Sample Org",
        ContactName: "Jordan Sample");

    [Fact]
    public void Identical_snapshots_produce_no_changes()
    {
        var before = Base();
        var after = Base();

        Assert.Empty(CrmChangeNotifyRules.BuildChanges(before, after));
    }

    [Fact]
    public void A_stage_change_is_reported_by_name()
    {
        var before = Base();
        var after = before with { StageName = "Proposal" };

        var changes = CrmChangeNotifyRules.BuildChanges(before, after);

        var change = Assert.Single(changes);
        Assert.Equal("Stage", change.Field);
        Assert.Equal("Qualified", change.OldValue);
        Assert.Equal("Proposal", change.NewValue);
    }

    [Fact]
    public void An_owner_reassignment_is_reported_by_name()
    {
        var before = Base();
        var after = before with { OwnerName = "Eli Sample" };

        var changes = CrmChangeNotifyRules.BuildChanges(before, after);

        var change = Assert.Single(changes);
        Assert.Equal("Owner", change.Field);
        Assert.Equal("Derrick Sample", change.OldValue);
        Assert.Equal("Eli Sample", change.NewValue);
    }

    [Fact]
    public void Amount_is_formatted_as_currency()
    {
        var before = Base();
        var after = before with { Amount = 12000m };

        var change = Assert.Single(CrmChangeNotifyRules.BuildChanges(before, after));

        Assert.Equal("Deal Amount", change.Field);
        Assert.Equal("$10,000", change.OldValue);
        Assert.Equal("$12,000", change.NewValue);
    }

    [Fact]
    public void A_null_amount_is_shown_as_none()
    {
        var before = Base();
        var after = before with { Amount = null };

        var change = Assert.Single(CrmChangeNotifyRules.BuildChanges(before, after));

        Assert.Equal("(none)", change.NewValue);
    }

    [Fact]
    public void Multiple_field_changes_are_all_reported()
    {
        var before = Base();
        var after = before with { Probability = 50, Amount = 20000m, NextAction = "Negotiate" };

        var changes = CrmChangeNotifyRules.BuildChanges(before, after);

        Assert.Equal(3, changes.Count);
        Assert.Contains(changes, c => c.Field == "Probability" && c.OldValue == "25%" && c.NewValue == "50%");
        Assert.Contains(changes, c => c.Field == "Deal Amount");
        Assert.Contains(changes, c => c.Field == "Next Action" && c.NewValue == "Negotiate");
    }

    [Fact]
    public void A_newly_assigned_owner_is_notified_but_not_in_the_general_batch()
    {
        var plan = CrmChangeNotifyRules.BuildRecipientPlan(
            editorUserId: "editor", ownerUserId: "new-owner", previousOwnerUserId: "old-owner");

        Assert.True(plan.NotifyNewOwner);
        Assert.False(plan.NotifyOwnerInGeneralBatch);
    }

    [Fact]
    public void An_unchanged_owner_is_only_in_the_general_batch()
    {
        var plan = CrmChangeNotifyRules.BuildRecipientPlan(
            editorUserId: "editor", ownerUserId: "owner", previousOwnerUserId: "owner");

        Assert.False(plan.NotifyNewOwner);
        Assert.True(plan.NotifyOwnerInGeneralBatch);
    }

    [Fact]
    public void The_editor_is_never_notified_about_their_own_edit()
    {
        var becameOwner = CrmChangeNotifyRules.BuildRecipientPlan(
            editorUserId: "editor", ownerUserId: "editor", previousOwnerUserId: "old-owner");
        var stayedOwner = CrmChangeNotifyRules.BuildRecipientPlan(
            editorUserId: "editor", ownerUserId: "editor", previousOwnerUserId: "editor");

        Assert.False(becameOwner.NotifyNewOwner);
        Assert.False(becameOwner.NotifyOwnerInGeneralBatch);
        Assert.False(stayedOwner.NotifyNewOwner);
        Assert.False(stayedOwner.NotifyOwnerInGeneralBatch);
    }

    [Fact]
    public void No_owner_means_no_owner_notification()
    {
        var plan = CrmChangeNotifyRules.BuildRecipientPlan(
            editorUserId: "editor", ownerUserId: null, previousOwnerUserId: null);

        Assert.False(plan.NotifyNewOwner);
        Assert.False(plan.NotifyOwnerInGeneralBatch);
    }
}
