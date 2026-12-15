using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmPotentialBackRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_falls_back_to_pipeline_when_no_from_is_given(string? from) =>
        Assert.Equal(CrmPotentialBackRules.Default, CrmPotentialBackRules.Resolve(from));

    [Theory]
    [InlineData("crm/board", "crm/board")]
    [InlineData("crm", "crm")]
    [InlineData("  crm/board  ", "crm/board")]
    public void Resolve_passes_through_a_same_app_relative_path(string from, string expected) =>
        Assert.Equal(expected, CrmPotentialBackRules.Resolve(from));

    [Theory]
    [InlineData("https://evil.example/phish")]
    [InlineData("http://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("javascript://alert(1)")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,evil")]
    [InlineData("mailto:evil@example.com")]
    [InlineData("\\evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("\\\\evil.example")]
    public void Resolve_rejects_an_off_site_target(string from) =>
        Assert.Equal(CrmPotentialBackRules.Default, CrmPotentialBackRules.Resolve(from));
}
