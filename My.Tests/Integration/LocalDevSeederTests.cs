using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using My.DAL.Data;
using My.DAL.Models;
using My.Functions.Helpers;
using My.Shared.Constants;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Integration;

/// <summary>The local-run seed creates the Dev people with their roles, and running it again changes nothing.</summary>
public class LocalDevSeederTests
{
    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(IntegrationTestConnection.ConnectionString));
        services.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        return services.BuildServiceProvider();
    }

    [SqlServerFact]
    public async Task Seed_creates_the_people_with_their_roles_and_is_safe_to_repeat()
    {
        // A throwaway domain keeps this off any real Dev people in the shared dev database.
        var domain = $"seed-{Guid.NewGuid():N}"[..14] + ".test";
        await using var provider = BuildServices();
        try
        {
            var first = await LocalDevSeeder.SeedAsync(provider, domain, NullLogger.Instance);
            var again = await LocalDevSeeder.SeedAsync(provider, domain, NullLogger.Instance);

            Assert.True(first > 0);
            Assert.Equal(0, again);

            using var scope = provider.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            foreach (var person in LocalSeedRules.People(domain))
            {
                var user = await users.FindByEmailAsync(person.Email);
                Assert.NotNull(user);
                Assert.True(user!.IsActive);
                Assert.False(user.IsArchived);
                Assert.Equal(person.FirstName, user.FirstName);
                var actual = await users.GetRolesAsync(user);
                Assert.Equal(person.Roles.OrderBy(r => r), actual.OrderBy(r => r));
            }

            var admin = await users.FindByEmailAsync($"admin@{domain}");
            Assert.True(await users.IsInRoleAsync(admin!, Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Crm)));
        }
        finally
        {
            await using var db = provider.GetRequiredService<ApplicationDbContext>();
            var seeded = await db.Users.Where(u => u.Email!.EndsWith("@" + domain)).ToListAsync();
            db.Users.RemoveRange(seeded);
            await db.SaveChangesAsync();
        }
    }

    [SqlServerFact]
    public async Task Seed_never_removes_roles_an_admin_added()
    {
        var domain = $"seed-{Guid.NewGuid():N}"[..14] + ".test";
        await using var provider = BuildServices();
        try
        {
            await LocalDevSeeder.SeedAsync(provider, domain, NullLogger.Instance);
            var extra = Constants.Roles.Scoped(Constants.Roles.Analyst, Constants.Scopes.Crm);
            using (var scope = provider.CreateScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                var manager = (await users.FindByEmailAsync($"manager@{domain}"))!;
                Assert.True((await users.AddToRoleAsync(manager, extra)).Succeeded);
            }

            await LocalDevSeeder.SeedAsync(provider, domain, NullLogger.Instance);

            using var check = provider.CreateScope();
            var u2 = check.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True(await u2.IsInRoleAsync((await u2.FindByEmailAsync($"manager@{domain}"))!, extra));
        }
        finally
        {
            await using var db = provider.GetRequiredService<ApplicationDbContext>();
            db.Users.RemoveRange(await db.Users.Where(u => u.Email!.EndsWith("@" + domain)).ToListAsync());
            await db.SaveChangesAsync();
        }
    }
}
