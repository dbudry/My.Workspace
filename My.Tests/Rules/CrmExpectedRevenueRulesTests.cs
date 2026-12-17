using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmExpectedRevenueRulesTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void Auto_calculate_only_when_enabled_and_not_overridden_by_hand(
        bool moduleAutoCalculateEnabled, bool fieldIsManual, bool expected) =>
        Assert.Equal(expected, CrmExpectedRevenueRules.ShouldAutoCalculate(moduleAutoCalculateEnabled, fieldIsManual));
}
