using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmBillingOverrideRulesTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("garbage", false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    [InlineData("True", true)]
    public void IsEnabled_defaults_off(string? value, bool expected) =>
        Assert.Equal(expected, CrmBillingOverrideRules.IsEnabled(value));
}
