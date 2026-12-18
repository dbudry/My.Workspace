using Roles = My.Shared.Constants.Constants.Roles;
using Scopes = My.Shared.Constants.Constants.Scopes;

namespace My.Shared.Rules;

/// <summary>A person created for a local run, with the roles they start with.</summary>
public sealed record LocalSeedPerson(string Email, string FirstName, string LastName, IReadOnlyList<string> Roles);

/// <summary>
/// The people (and their roles) a local run starts with <b>when it is explicitly opted in</b> (<see cref="EnabledKey"/>), so every module — CRM included — is usable from the
/// first sign-in without hand-assigning roles. These match the people the local test sign-in offers
/// (see docs/LOCAL-TESTING.md). Built from <see cref="Roles"/>, never from literal role names.
/// </summary>
public static class LocalSeedRules
{
    public const string DefaultEmailDomain = "example.com";

    /// <summary>
    /// Setting / env var that must be exactly <c>true</c> for the API to seed anyone. Nothing seeds by default:
    /// only <c>Scripts/dev-local.sh</c> sets it (turn it off there with <c>LOCAL_SEED=0</c>).
    /// </summary>
    public const string EnabledKey = "LocalSeed__Enabled";

    /// <summary>True only for an explicit <c>true</c>; anything else, including nothing, is off.</summary>
    public static bool IsEnabled(string? value) =>
        string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The first configured allowed domain, or <see cref="DefaultEmailDomain"/>.</summary>
    public static string DomainFrom(string? allowedDomains) =>
        GoogleIdentityRules.ParseAllowedDomains(allowedDomains).FirstOrDefault() ?? DefaultEmailDomain;

    public static IReadOnlyList<LocalSeedPerson> People(string emailDomain)
    {
        var domain = string.IsNullOrWhiteSpace(emailDomain) ? DefaultEmailDomain : emailDomain.Trim().TrimStart('@');
        static string R(string role, string scope) => Roles.Scoped(role, scope);

        return new[]
        {
            // Everything, including the workspace-setup Admin role and each module's top role.
            new LocalSeedPerson($"admin@{domain}", "Dev", "Admin", new[]
            {
                Roles.Admin,
                R(Roles.Manager, Scopes.Tyme), R(Roles.UserAccess, Scopes.Tyme),
                R(Roles.Editor, Scopes.Intranet), R(Roles.Navigation, Scopes.Intranet), R(Roles.UserAccess, Scopes.Intranet),
                R(Roles.Editor, Scopes.Organizations), R(Roles.Manager, Scopes.Organizations), R(Roles.UserAccess, Scopes.Organizations),
                R(Roles.Manager, Scopes.Expenses), R(Roles.UserAccess, Scopes.Expenses),
                R(Roles.Manager, Scopes.Crm), R(Roles.UserAccess, Scopes.Crm), R(Roles.Analyst, Scopes.Crm)
            }),
            // Runs teams: manager level in Tyme and CRM, editing elsewhere.
            new LocalSeedPerson($"manager@{domain}", "Dev", "Manager", new[]
            {
                R(Roles.Manager, Scopes.Tyme),
                R(Roles.Manager, Scopes.Crm),
                R(Roles.Editor, Scopes.Intranet),
                R(Roles.Editor, Scopes.Organizations),
                R(Roles.User, Scopes.Expenses)
            }),
            // An everyday user: basic access to each module.
            new LocalSeedPerson($"user@{domain}", "Dev", "User", new[]
            {
                R(Roles.User, Scopes.Tyme),
                R(Roles.User, Scopes.Intranet),
                R(Roles.User, Scopes.Organizations),
                R(Roles.User, Scopes.Expenses),
                R(Roles.User, Scopes.Crm)
            })
        };
    }
}
