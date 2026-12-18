using My.Shared.Constants;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class LocalSeedRulesTests
{
    [Fact]
    public void Every_seeded_role_is_one_the_app_can_assign()
    {
        // Guards against drift: a role renamed or removed in Constants must not linger in the seed.
        foreach (var person in LocalSeedRules.People("example.com"))
            foreach (var role in person.Roles)
                Assert.True(Constants.Roles.IsAssignableRole(role), $"{person.Email}: '{role}' is not an assignable role");
    }

    [Fact]
    public void People_match_the_local_sign_in_and_are_unique()
    {
        var people = LocalSeedRules.People("example.com");

        Assert.Equal(new[] { "admin@example.com", "manager@example.com", "user@example.com" }, people.Select(p => p.Email));
        Assert.Equal(people.Count, people.Select(p => p.Email).Distinct().Count());
        foreach (var person in people)
            Assert.Equal(person.Roles.Count, person.Roles.Distinct().Count());
    }

    [Fact]
    public void Only_the_admin_gets_the_global_admin_role()
    {
        var people = LocalSeedRules.People("example.com");

        Assert.Contains(Constants.Roles.Admin, people.Single(p => p.Email.StartsWith("admin@")).Roles);
        Assert.DoesNotContain(people.Where(p => !p.Email.StartsWith("admin@")), p => p.Roles.Contains(Constants.Roles.Admin));
    }

    [Fact]
    public void Every_module_including_crm_is_reachable_by_each_person()
    {
        foreach (var person in LocalSeedRules.People("example.com"))
            foreach (var scope in new[] { Constants.Scopes.Tyme, Constants.Scopes.Intranet, Constants.Scopes.Organizations, Constants.Scopes.Expenses, Constants.Scopes.Crm })
                Assert.Contains(person.Roles, r => r.EndsWith(":" + scope, StringComparison.Ordinal));
    }

    [Fact]
    public void The_manager_has_manager_level_in_tyme_and_crm_and_the_user_does_not()
    {
        var people = LocalSeedRules.People("example.com");
        var manager = people.Single(p => p.Email.StartsWith("manager@")).Roles;
        var user = people.Single(p => p.Email.StartsWith("user@")).Roles;

        Assert.Contains(Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Crm), manager);
        Assert.Contains(Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Tyme), manager);
        Assert.DoesNotContain(user, r => r.StartsWith(Constants.Roles.Manager + ":", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("corp.test", "corp.test")]
    [InlineData("@corp.test", "corp.test")]
    [InlineData("  corp.test  ", "corp.test")]
    [InlineData("", "example.com")]
    [InlineData(null, "example.com")]
    public void People_use_the_given_domain_and_fall_back_to_example(string? domain, string expected)
    {
        Assert.All(LocalSeedRules.People(domain!), p => Assert.EndsWith("@" + expected, p.Email));
    }

    [Theory]
    [InlineData("corp.test,other.test", "corp.test")]
    [InlineData("corp.test", "corp.test")]
    [InlineData("", "example.com")]
    [InlineData(null, "example.com")]
    public void Domain_comes_from_the_first_allowed_domain(string? allowed, string expected)
    {
        Assert.Equal(expected, LocalSeedRules.DomainFrom(allowed));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("  true ", true)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    [InlineData("yes", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Seeding_is_off_unless_explicitly_set_to_true(string? value, bool expected)
    {
        Assert.Equal(expected, LocalSeedRules.IsEnabled(value));
    }
}
