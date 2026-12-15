using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class AccountNameRulesTests
{
    [Theory]
    [InlineData("Sample Org", null, "Sample Org")]
    [InlineData("Sample Org", "", "Sample Org")]
    [InlineData("Sample Org", "  ", "Sample Org")]
    [InlineData("Sample Org", "Planning", "Sample Org - Planning")]
    [InlineData(null, "Planning", null)]
    [InlineData("", "Planning", null)]
    public void Compose_shows_the_department_after_the_organization(string? organization, string? department, string? expected) =>
        Assert.Equal(expected, AccountNameRules.Compose(organization, department));
}
