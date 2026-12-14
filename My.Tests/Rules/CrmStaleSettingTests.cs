using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using My.Shared.Validation;
using Xunit;

namespace My.Tests.Rules;

public class CrmStaleSettingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null, 14)]
    [InlineData("", 14)]
    [InlineData("abc", 14)]
    [InlineData("0", 14)]
    [InlineData("366", 14)]
    [InlineData("-3", 14)]
    [InlineData("1", 1)]
    [InlineData("30", 30)]
    [InlineData("365", 365)]
    public void Saved_days_fall_back_to_the_default_when_missing_or_out_of_range(string? saved, int expected) =>
        Assert.Equal(expected, CrmStaleRules.ParseDays(saved));

    [Fact]
    public void A_longer_threshold_keeps_a_potential_fresh()
    {
        var lastActivity = Now.AddDays(-20);

        Assert.True(CrmStaleRules.IsStale(lastActivity, CrmStageRules.Open, Now, 14));
        Assert.False(CrmStaleRules.IsStale(lastActivity, CrmStageRules.Open, Now, 30));
    }

    [Fact]
    public void The_cutoff_uses_the_given_days() =>
        Assert.Equal(Now.AddDays(-30), CrmStaleRules.Cutoff(Now, 30));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(14, true)]
    [InlineData(365, true)]
    [InlineData(366, false)]
    public void The_days_setting_must_be_in_range(int days, bool valid) =>
        Assert.Equal(valid, new CrmStaleSettingsDtoValidator().Validate(new CrmStaleSettingsDto { Days = days }).IsValid);
}
