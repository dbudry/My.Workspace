using Xunit;
using My.Shared.Rules;
using AppRoles = My.Shared.Constants.Constants.Roles;
using Scopes = My.Shared.Constants.Constants.Scopes;

namespace My.Tests.Rules;

public class FirstUserBootstrapRulesTests
{
    [Fact]
    public void First_user_is_a_global_admin()
    {
        Assert.Contains(AppRoles.Admin, FirstUserBootstrapRules.RoleNames);
    }

    [Theory]
    [InlineData(Scopes.Tyme)]
    [InlineData(Scopes.Intranet)]
    [InlineData(Scopes.Organizations)]
    [InlineData(Scopes.Expenses)]
    [InlineData(Scopes.Crm)]
    public void First_user_can_manage_who_has_access_in_every_module(string scope)
    {
        Assert.Contains(AppRoles.Scoped(AppRoles.UserAccess, scope), FirstUserBootstrapRules.RoleNames);
    }

    [Fact]
    public void First_user_can_open_the_CRM_module()
    {
        Assert.Contains(AppRoles.Scoped(AppRoles.Manager, Scopes.Crm), FirstUserBootstrapRules.RoleNames);
    }

    [Fact]
    public void Every_scoped_role_is_one_an_admin_may_assign_and_none_repeat()
    {
        var scoped = FirstUserBootstrapRules.RoleNames.Where(r => r != AppRoles.Admin).ToList();
        Assert.All(scoped, r => Assert.True(AppRoles.IsAssignableRole(r), r));
        Assert.Equal(FirstUserBootstrapRules.RoleNames.Count, FirstUserBootstrapRules.RoleNames.Distinct().Count());
    }
}
