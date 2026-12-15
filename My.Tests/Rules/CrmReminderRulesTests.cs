using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmReminderRulesTests
{
    private static readonly DateTime Today = new(2026, 11, 12, 13, 0, 0);

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("nonsense", false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    [InlineData("True", true)]
    public void Reminders_are_off_unless_the_setting_says_true(string? value, bool expected) =>
        Assert.Equal(expected, CrmReminderRules.IsEnabled(value));

    [Fact]
    public void An_open_potential_due_today_or_earlier_is_included()
    {
        Assert.True(CrmReminderRules.IsIncluded(new DateTime(2026, 11, 12), CrmStageRules.Open, Today));
        Assert.True(CrmReminderRules.IsIncluded(new DateTime(2026, 10, 1), CrmStageRules.Open, Today));
    }

    [Fact]
    public void A_future_or_missing_due_date_is_not_included()
    {
        Assert.False(CrmReminderRules.IsIncluded(new DateTime(2026, 11, 13), CrmStageRules.Open, Today));
        Assert.False(CrmReminderRules.IsIncluded(null, CrmStageRules.Open, Today));
    }

    [Theory]
    [InlineData(CrmStageRules.ClosedWon)]
    [InlineData(CrmStageRules.ClosedLost)]
    public void A_closed_potential_is_never_included(string outcome) =>
        Assert.False(CrmReminderRules.IsIncluded(new DateTime(2026, 10, 1), outcome, Today));

    [Fact]
    public void Subject_counts_actions_and_overdue()
    {
        var due = new CrmReminderItem("1", "A", null, "Call", new DateTime(2026, 11, 12));
        var late = new CrmReminderItem("2", "B", null, "Email", new DateTime(2026, 11, 1));

        Assert.Equal("CRM: 1 next action due today", CrmReminderRules.Subject([due], Today));
        Assert.Equal("CRM: 2 next actions due or overdue (1 overdue)", CrmReminderRules.Subject([due, late], Today));
    }

    [Fact]
    public void Body_lists_overdue_before_due_today_with_links()
    {
        var due = new CrmReminderItem("p-1", "Sample renewal", "Sample Org", "Send quote", new DateTime(2026, 11, 12));
        var late = new CrmReminderItem("p-2", "Beta upsell", null, null, new DateTime(2026, 11, 1));

        var text = CrmReminderRules.PlainText("Sam", [due, late], Today, "https://my.example.com/");

        Assert.StartsWith("Hi Sam,", text);
        Assert.True(text.IndexOf("Overdue (1)") < text.IndexOf("Due today (1)"));
        Assert.Contains("- Sample renewal - Sample Org", text);
        Assert.Contains("Send quote, due 2026-11-12", text);
        Assert.Contains("Next action not described, due 2026-11-01", text);
        Assert.Contains("https://my.example.com/crm/potential/p-1", text);
    }

    [Fact]
    public void Body_omits_an_empty_group()
    {
        var late = new CrmReminderItem("p-2", "Beta", null, "Call", new DateTime(2026, 11, 1));

        var text = CrmReminderRules.PlainText("Sam", [late], Today, "https://x");

        Assert.Contains("Overdue (1)", text);
        Assert.DoesNotContain("Due today", text);
    }
}
