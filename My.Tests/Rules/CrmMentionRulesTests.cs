using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmMentionRulesTests
{
    private static readonly List<CrmUserDto> Users =
    [
        new() { UserId = "1", Name = "Derrick Sample" },
        new() { UserId = "2", Name = "Dana Sample" },
        new() { UserId = "3", Name = "Marcus Sample" }
    ];

    [Fact]
    public void A_blank_query_returns_all_users_sorted_by_name()
    {
        var result = CrmMentionRules.FilterUsers(Users, null);

        Assert.Equal(["Dana Sample", "Derrick Sample", "Marcus Sample"], result.Select(u => u.Name));
    }

    [Fact]
    public void A_short_prefix_matches_multiple_users()
    {
        var result = CrmMentionRules.FilterUsers(Users, "D");

        Assert.Equal(["Dana Sample", "Derrick Sample"], result.Select(u => u.Name));
    }

    [Fact]
    public void A_longer_prefix_narrows_to_one_user()
    {
        var result = CrmMentionRules.FilterUsers(Users, "Der");

        Assert.Equal(["Derrick Sample"], result.Select(u => u.Name));
    }

    [Fact]
    public void The_match_is_case_insensitive()
    {
        var result = CrmMentionRules.FilterUsers(Users, "marcus");

        Assert.Equal(["Marcus Sample"], result.Select(u => u.Name));
    }

    [Fact]
    public void No_match_returns_an_empty_list() =>
        Assert.Empty(CrmMentionRules.FilterUsers(Users, "zzz"));
}
