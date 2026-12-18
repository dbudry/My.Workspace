using Roles = My.Shared.Constants.Constants.Roles;
using Scopes = My.Shared.Constants.Constants.Scopes;

namespace My.Shared.Rules;

/// <summary>
/// The roles the very first person to sign in to an empty workspace starts with, so they can open every module and then
/// add everyone else. Built from <see cref="Roles"/> and <see cref="Scopes"/>, never from literal role names.
/// </summary>
public static class FirstUserBootstrapRules
{
    /// <summary>Global Admin plus the top operational role and User Access in each module (CRM included).</summary>
    public static IReadOnlyList<string> RoleNames { get; } = new[]
    {
        Roles.Admin,
        Roles.Scoped(Roles.Manager, Scopes.Tyme),
        Roles.Scoped(Roles.UserAccess, Scopes.Tyme),
        Roles.Scoped(Roles.Editor, Scopes.Intranet),
        Roles.Scoped(Roles.Navigation, Scopes.Intranet),
        Roles.Scoped(Roles.UserAccess, Scopes.Intranet),
        Roles.Scoped(Roles.Editor, Scopes.Organizations),
        Roles.Scoped(Roles.Manager, Scopes.Organizations),
        Roles.Scoped(Roles.UserAccess, Scopes.Organizations),
        Roles.Scoped(Roles.Manager, Scopes.Expenses),
        Roles.Scoped(Roles.UserAccess, Scopes.Expenses),
        Roles.Scoped(Roles.Manager, Scopes.Crm),
        Roles.Scoped(Roles.UserAccess, Scopes.Crm)
    };
}
