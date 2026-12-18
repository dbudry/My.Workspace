using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using My.DAL.Models;
using My.Shared.Rules;

namespace My.Functions.Helpers;

/// <summary>
/// Creates the local-run people from <see cref="LocalSeedRules"/> and gives them their roles, through the same
/// Identity stack provisioning uses. Idempotent and additive: existing people are kept and only missing roles are
/// added (a role an admin removed from a seeded person is added back on the next start — reset the database for a
/// clean slate). Only ever called for a local run; see <c>Program.cs</c>.
/// </summary>
internal static class LocalDevSeeder
{
    /// <returns>How many people and role assignments were created.</returns>
    public static async Task<int> SeedAsync(IServiceProvider services, string emailDomain, ILogger logger)
    {
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        var changes = 0;

        foreach (var person in LocalSeedRules.People(emailDomain))
        {
            var user = await users.FindByEmailAsync(person.Email);
            if (user == null)
            {
                user = new ApplicationUser
                {
                    Id = Guid.NewGuid().ToString(),
                    UserName = person.Email,
                    NormalizedUserName = person.Email.ToUpperInvariant(),
                    Email = person.Email,
                    NormalizedEmail = person.Email.ToUpperInvariant(),
                    EmailConfirmed = true,
                    FirstName = person.FirstName,
                    LastName = person.LastName,
                    IsActive = true
                };
                IdentityUserHealing.EnsureStamps(user);
                var created = await users.CreateAsync(user);
                if (!created.Succeeded)
                {
                    logger.LogWarning("Local seed: could not create {Email}: {Errors}", person.Email,
                        string.Join(", ", created.Errors.Select(e => e.Description)));
                    continue;
                }
                changes++;
            }

            foreach (var roleName in person.Roles)
            {
                if (!await roles.RoleExistsAsync(roleName))
                {
                    var description = roleName.Contains(':')
                        ? $"{roleName.Split(':')[0]}-level role for the {roleName.Split(':')[1]} module."
                        : "Global role.";
                    await roles.CreateAsync(new ApplicationRole { Name = roleName, Description = description });
                }

                if (await users.IsInRoleAsync(user, roleName))
                    continue;

                var added = await users.AddToRoleAsync(user, roleName);
                if (added.Succeeded)
                    changes++;
                else
                    logger.LogWarning("Local seed: could not add {Role} to {Email}: {Errors}", roleName, person.Email,
                        string.Join(", ", added.Errors.Select(e => e.Description)));
            }
        }

        return changes;
    }
}
