using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Shared.Constants;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;

namespace My.Functions;

public partial class CrmFunctions
{
    [Function("GetCrmRelationshipTypes")]
    public async Task<IActionResult> GetRelationshipTypesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmrelationshiptypes")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireAuthenticated(principal, out _) is { } denied) return denied;

        var types = await RelationshipTypesAsync();
        return new OkObjectResult(types.Select(type => new CrmRelationshipTypeDto
        {
            Name = type.Name,
            Description = type.Description
        }).ToList());
    }

    [Function("SaveCrmRelationshipTypes")]
    public async Task<IActionResult> SaveRelationshipTypesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmrelationshiptypes")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Manager) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, saveRelationshipTypesValidator);
        if (error != null) return error;

        var proposed = dto!.Types
            .Select(type => new CrmRelationshipType(type.Name?.Trim() ?? "", type.Description?.Trim() ?? ""))
            .ToList();
        var usageRows = await db.Contacts.AsNoTracking()
            .Where(contact => contact.RelationshipType != null && contact.RelationshipType != "")
            .GroupBy(contact => contact.RelationshipType!)
            .Select(group => new { Name = group.Key, Count = group.Count() })
            .ToListAsync();
        var usage = usageRows.ToDictionary(row => row.Name, row => row.Count, StringComparer.OrdinalIgnoreCase);
        var problem = CrmRelationshipTypeRules.ValidateUpdate(proposed, usage);
        if (problem != null)
            return new BadRequestObjectResult(problem);

        await UpsertSettingAsync(
            Constants.SettingKeys.CrmRelationshipTypes,
            CrmRelationshipTypeRules.Serialize(proposed),
            "JSON array of CRM relationship types (name and description) stored on contacts.");
        await db.SaveChangesAsync();
        return new OkObjectResult(CrmRelationshipTypeRules.Order(proposed).Select(type => new CrmRelationshipTypeDto
        {
            Name = type.Name,
            Description = type.Description
        }).ToList());
    }

    [Function("GetCrmLostReasons")]
    public async Task<IActionResult> GetLostReasonsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmlostreasons")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireAuthenticated(principal, out _) is { } denied) return denied;
        return new OkObjectResult(await LostReasonsAsync());
    }

    [Function("SaveCrmLostReasons")]
    public Task<IActionResult> SaveLostReasonsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmlostreasons")] HttpRequestData req) =>
        SavePickListAsync(
            req,
            Constants.SettingKeys.CrmLostReasons,
            "lost reason",
            db.Potentials.AsNoTracking().Select(p => p.LostReason),
            "JSON array of reasons a CRM potential can be lost.");

    [Function("GetCrmSources")]
    public async Task<IActionResult> GetSourcesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmsources")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireAuthenticated(principal, out _) is { } denied) return denied;
        return new OkObjectResult(await SourcesAsync());
    }

    [Function("SaveCrmSources")]
    public Task<IActionResult> SaveSourcesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmsources")] HttpRequestData req) =>
        SavePickListAsync(
            req,
            Constants.SettingKeys.CrmSources,
            "source",
            db.Potentials.AsNoTracking().Select(p => p.Source),
            "JSON array of places a CRM potential can come from.");

    private async Task<IActionResult> SavePickListAsync(
        HttpRequestData req,
        string settingKey,
        string label,
        IQueryable<string?> usedValues,
        string description)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Manager) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, savePickListValidator);
        if (error != null) return error;

        var proposed = CrmPickListRules.Clean(dto!.Items);
        var usageRows = await usedValues
            .Where(value => value != null && value != "")
            .GroupBy(value => value!)
            .Select(group => new { Name = group.Key, Count = group.Count() })
            .ToListAsync();
        var usage = usageRows.ToDictionary(row => row.Name, row => row.Count, StringComparer.OrdinalIgnoreCase);
        var problem = CrmPickListRules.ValidateUpdate(label, proposed, usage);
        if (problem != null)
            return new BadRequestObjectResult(problem);

        await UpsertSettingAsync(settingKey, CrmPickListRules.Serialize(proposed), description);
        await db.SaveChangesAsync();
        return new OkObjectResult(CrmPickListRules.Sort(proposed));
    }

    [Function("GetCrmStaleDays")]
    public async Task<IActionResult> GetStaleDaysAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmstaledays")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireAuthenticated(principal, out _) is { } denied) return denied;
        return new OkObjectResult(new CrmStaleSettingsDto { Days = await StaleDaysAsync() });
    }

    [Function("SaveCrmStaleDays")]
    public async Task<IActionResult> SaveStaleDaysAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmstaledays")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Manager) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, staleSettingsValidator);
        if (error != null) return error;

        await UpsertSettingAsync(
            Constants.SettingKeys.CrmStaleDays,
            dto!.Days.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "Days without activity before an open CRM potential is stale.");
        await db.SaveChangesAsync();
        return new OkObjectResult(new CrmStaleSettingsDto { Days = dto.Days });
    }

    private async Task<int> StaleDaysAsync()
    {
        var value = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.CrmStaleDays)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        return CrmStaleRules.ParseDays(value);
    }

    [Function("GetCrmAutoCalculate")]
    public async Task<IActionResult> GetAutoCalculateAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmautocalculate")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out _) is { } denied) return denied;
        return new OkObjectResult(new CrmAutoCalculateSettingsDto { Enabled = await AutoCalculateEnabledAsync() });
    }

    [Function("SaveCrmAutoCalculate")]
    public async Task<IActionResult> SaveAutoCalculateAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmautocalculate")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Manager) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, autoCalculateSettingsValidator);
        if (error != null) return error;

        await UpsertSettingAsync(
            Constants.SettingKeys.CrmAutoCalculateExpectedRevenue,
            dto!.Enabled.ToString(),
            "Whether CRM Expected Revenue keeps itself in sync with Amount x Probability.");
        await db.SaveChangesAsync();
        return new OkObjectResult(new CrmAutoCalculateSettingsDto { Enabled = dto.Enabled });
    }

    private async Task<bool> AutoCalculateEnabledAsync()
    {
        var value = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.CrmAutoCalculateExpectedRevenue)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        return !bool.TryParse(value, out var enabled) || enabled;
    }

    [Function("GetCrmFollowSettings")]
    public async Task<IActionResult> GetFollowSettingsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmfollowsettings")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.User) is { } denied)
            return denied;

        var value = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.CrmFollowSystemDefault)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();

        return new OkObjectResult(new CrmFollowSettingsDto
        {
            SystemDefault = CrmFollowRules.IsSystemDefault(value)
        });
    }

    private static readonly string[] CrmUserRoleNames =
    [
        Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Crm),
        Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Crm),
        Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Crm),
        Constants.Roles.Scoped(Constants.Roles.Analyst, Constants.Scopes.Crm)
    ];

    /// <summary>Active, unarchived users who hold a CRM role.</summary>
    private IQueryable<My.DAL.Models.ApplicationUser> CrmUsersQuery() =>
        db.Users.AsNoTracking()
            .Where(user => user.IsActive
                && !user.IsArchived
                && (from userRole in db.UserRoles
                    join role in db.Roles on userRole.RoleId equals role.Id
                    where userRole.UserId == user.Id && role.Name != null && CrmUserRoleNames.Contains(role.Name)
                    select userRole.UserId).Any());

    [Function("GetCrmUsers")]
    public async Task<IActionResult> GetCrmUsersAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmusers")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.User) is { } denied)
            return denied;

        var users = await CrmUsersQuery()
            .Select(user => new { user.Id, user.FirstName, user.LastName, user.Email })
            .ToListAsync();
        return new OkObjectResult(users
            .Select(user => new CrmUserDto
            {
                UserId = user.Id,
                Name = UserDisplayNameRules.Resolve(user.FirstName, user.LastName, user.Email),
                Email = user.Email
            })
            .OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }
}
