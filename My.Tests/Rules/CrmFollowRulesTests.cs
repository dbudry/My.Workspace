using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmFollowRulesTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("not-a-bool", false)]
    public void System_default_parses_or_falls_back(string? value, bool expected) =>
        Assert.Equal(expected, CrmFollowRules.IsSystemDefault(value));

    [Fact]
    public void Per_item_override_wins_over_everything()
    {
        Assert.True(CrmFollowRules.EffectiveFollow(systemDefault: false, personalDefault: false, perItemOverride: true));
        Assert.False(CrmFollowRules.EffectiveFollow(systemDefault: true, personalDefault: true, perItemOverride: false));
    }

    [Fact]
    public void Personal_default_wins_over_system_default_when_there_is_no_item_override()
    {
        Assert.False(CrmFollowRules.EffectiveFollow(systemDefault: true, personalDefault: false, perItemOverride: null));
        Assert.True(CrmFollowRules.EffectiveFollow(systemDefault: false, personalDefault: true, perItemOverride: null));
    }

    [Fact]
    public void System_default_wins_when_nothing_else_is_set()
    {
        Assert.False(CrmFollowRules.EffectiveFollow(systemDefault: false, personalDefault: null, perItemOverride: null));
        Assert.True(CrmFollowRules.EffectiveFollow(systemDefault: true, personalDefault: null, perItemOverride: null));
    }
}
