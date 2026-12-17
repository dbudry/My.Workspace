using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmPotentialContactRulesTests
{
    [Fact]
    public void Normalize_drops_blanks_repeats_and_the_main_contact_and_keeps_order() =>
        Assert.Equal(["c", "a"], CrmPotentialContactRules.Normalize("main", ["c", " ", "main", "a", "c", null]));

    [Fact]
    public void Normalize_of_nothing_is_empty() => Assert.Empty(CrmPotentialContactRules.Normalize(null, null));

    [Fact]
    public void No_additional_contacts_is_always_fine() =>
        Assert.Null(CrmPotentialContactRules.Problem(null, null, []));

    [Theory]
    [InlineData(null, "main")]
    [InlineData("org", null)]
    public void Additional_contacts_need_an_account_and_a_main_contact(string? org, string? main) =>
        Assert.NotNull(CrmPotentialContactRules.Problem(org, main, ["a"]));

    [Fact]
    public void Too_many_additional_contacts_are_refused()
    {
        var ids = Enumerable.Range(0, CrmPotentialContactRules.MaxAdditional + 1).Select(i => $"c{i}").ToList();
        Assert.NotNull(CrmPotentialContactRules.Problem("org", "main", ids));
        Assert.Null(CrmPotentialContactRules.Problem("org", "main", ids.Take(CrmPotentialContactRules.MaxAdditional).ToList()));
    }
}
