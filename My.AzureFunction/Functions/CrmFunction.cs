using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using My.DAL.Data;
using My.DAL.Models;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Functions.Services;
using My.Shared.Constants;
using My.Shared.Dtos.Contact;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using My.Shared.Rules;
using My.Shared.Validation;

namespace My.Functions;

public partial class CrmFunctions
{
    private readonly ApplicationDbContext db;
    private readonly GoogleDriveService drive;
    private readonly CrmDiscussionMailer mailer;
    private readonly IValidator<CreatePotentialDto> createPotentialValidator;
    private readonly IValidator<UpdatePotentialDto> updatePotentialValidator;
    private readonly IValidator<SetPotentialArchivedDto> archiveValidator;
    private readonly IValidator<CreatePotentialStatusDto> createStatusValidator;
    private readonly IValidator<CreateCrmDiscussionDto> createDiscussionValidator;
    private readonly IValidator<CreateCrmStageDto> createStageValidator;
    private readonly IValidator<UpdateCrmStageDto> updateStageValidator;
    private readonly IValidator<ReorderCrmStagesDto> reorderStagesValidator;
    private readonly IValidator<SaveCrmRelationshipTypesDto> saveRelationshipTypesValidator;
    private readonly IValidator<SaveCrmPickListDto> savePickListValidator;
    private readonly IValidator<CrmStaleSettingsDto> staleSettingsValidator;
    private readonly IValidator<CrmAutoCalculateSettingsDto> autoCalculateSettingsValidator;
    private readonly IValidator<UploadCrmAttachmentDto> uploadAttachmentValidator;
    private readonly IValidator<MoveCrmAttachmentStageDto> moveAttachmentValidator;
    private readonly IValidator<MovePotentialStageDto> moveStageValidator;
    private readonly IValidator<SetNextActionDto> setNextActionValidator;
    private readonly IValidator<BulkUpdatePotentialsDto> bulkUpdateValidator;
    private readonly IValidator<UpdateContactDto> updateContactValidator;
    private readonly IValidator<CreateContactDto> createContactValidator;
    private readonly IValidator<SetCrmFollowDto> setFollowValidator;

    public CrmFunctions(
        ApplicationDbContext db,
        GoogleDriveService drive,
        CrmDiscussionMailer mailer,
        IValidator<CreatePotentialDto> createPotentialValidator,
        IValidator<UpdatePotentialDto> updatePotentialValidator,
        IValidator<SetPotentialArchivedDto> archiveValidator,
        IValidator<CreatePotentialStatusDto> createStatusValidator,
        IValidator<CreateCrmDiscussionDto> createDiscussionValidator,
        IValidator<CreateCrmStageDto> createStageValidator,
        IValidator<UpdateCrmStageDto> updateStageValidator,
        IValidator<ReorderCrmStagesDto> reorderStagesValidator,
        IValidator<SaveCrmRelationshipTypesDto> saveRelationshipTypesValidator,
        IValidator<SaveCrmPickListDto> savePickListValidator,
        IValidator<CrmStaleSettingsDto> staleSettingsValidator,
        IValidator<CrmAutoCalculateSettingsDto> autoCalculateSettingsValidator,
        IValidator<UploadCrmAttachmentDto> uploadAttachmentValidator,
        IValidator<MoveCrmAttachmentStageDto> moveAttachmentValidator,
        IValidator<MovePotentialStageDto> moveStageValidator,
        IValidator<SetNextActionDto> setNextActionValidator,
        IValidator<BulkUpdatePotentialsDto> bulkUpdateValidator,
        IValidator<UpdateContactDto> updateContactValidator,
        IValidator<CreateContactDto> createContactValidator,
        IValidator<SetCrmFollowDto> setFollowValidator)
    {
        this.db = db;
        this.drive = drive;
        this.mailer = mailer;
        this.createPotentialValidator = createPotentialValidator;
        this.updatePotentialValidator = updatePotentialValidator;
        this.archiveValidator = archiveValidator;
        this.createStatusValidator = createStatusValidator;
        this.createDiscussionValidator = createDiscussionValidator;
        this.createStageValidator = createStageValidator;
        this.updateStageValidator = updateStageValidator;
        this.reorderStagesValidator = reorderStagesValidator;
        this.saveRelationshipTypesValidator = saveRelationshipTypesValidator;
        this.savePickListValidator = savePickListValidator;
        this.staleSettingsValidator = staleSettingsValidator;
        this.autoCalculateSettingsValidator = autoCalculateSettingsValidator;
        this.uploadAttachmentValidator = uploadAttachmentValidator;
        this.moveAttachmentValidator = moveAttachmentValidator;
        this.moveStageValidator = moveStageValidator;
        this.setNextActionValidator = setNextActionValidator;
        this.bulkUpdateValidator = bulkUpdateValidator;
        this.updateContactValidator = updateContactValidator;
        this.createContactValidator = createContactValidator;
        this.setFollowValidator = setFollowValidator;
    }

    [Function("GetCrmPotentials")]
    public async Task<IActionResult> GetPotentialsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmpotentials")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out var userId) is { } denied) return denied;

        var query = HttpListQueryParser.ParseListQuery(req);
        var mineOnly = string.Equals(req.Query["mine"], "true", StringComparison.OrdinalIgnoreCase);
        var staleOnly = string.Equals(req.Query["stale"], "true", StringComparison.OrdinalIgnoreCase);
        var followingOnly = string.Equals(req.Query["following"], "true", StringComparison.OrdinalIgnoreCase);
        var stageId = BlankToNull(req.Query["stage"]);
        var organizationId = BlankToNull(req.Query["organizationId"]);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();

        var rows = db.Potentials.AsNoTracking().Where(p => query.IncludeArchived || !p.IsArchived);
        if (stageId != null)
            rows = rows.Where(p => p.CrmStageId == stageId);
        if (organizationId != null)
            rows = rows.Where(p => p.OrganizationId == organizationId);
        if (mineOnly)
            rows = rows.Where(p => p.OwnerUserId == userId);
        if (staleOnly)
        {
            rows = rows.Where(CrmPotentialQueries.IsStale(DateTimeOffset.UtcNow, await StaleDaysAsync()));
        }
        if (followingOnly)
            rows = await FollowingOnlyAsync(rows, userId);
        if (search != null)
            rows = rows.Where(p => p.Name.Contains(search));

        var total = await rows.CountAsync();
        var pageSize = query.EffectivePageSize;
        var page = query.PageNumber < 1 ? 1 : query.PageNumber;
        var items = await ProjectList(rows)
            .OrderBy(p => p.ExpectedCloseDate == null)
            .ThenBy(p => p.ExpectedCloseDate)
            .ThenBy(p => p.Name)
            .ThenBy(p => p.PotentialId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();
        await FillLastActivityAsync(items);
        await FillIsFollowingAsync(items, userId);
        var ownerNames = await OwnerNamesAsync(items.Select(item => item.OwnerUserId));
        foreach (var item in items)
            item.OwnerName = item.OwnerUserId != null && ownerNames.TryGetValue(item.OwnerUserId, out var ownerName) ? ownerName : null;
        return Page(items, total, pageSize, page);
    }

    /// <summary>Capped list for the Dashboard "CRM following" widget.</summary>
    public const int FollowingWidgetMaxRows = 10;

    [Function("GetCrmFollowing")]
    public async Task<IActionResult> GetFollowingAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmfollowing")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out var userId) is { } denied) return denied;

        var rows = await FollowingOnlyAsync(db.Potentials.AsNoTracking().Where(p => !p.IsArchived), userId);
        var items = await ProjectList(rows)
            .OrderBy(p => p.NextActionDue == null)
            .ThenBy(p => p.NextActionDue)
            .ThenBy(p => p.Name)
            .ThenBy(p => p.PotentialId)
            .Take(FollowingWidgetMaxRows)
            .ToListAsync();
        var ownerNames = await OwnerNamesAsync(items.Select(item => item.OwnerUserId));
        foreach (var item in items)
        {
            item.IsFollowing = true;
            item.OwnerName = item.OwnerUserId != null && ownerNames.TryGetValue(item.OwnerUserId, out var ownerName) ? ownerName : null;
        }
        return new OkObjectResult(items);
    }

    [Function("GetCrmPotential")]
    public async Task<IActionResult> GetPotentialAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmpotentials/{id}")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out var userId) is { } denied) return denied;

        var row = await ProjectDetail(db.Potentials.AsNoTracking().Where(p => p.PotentialId == id))
            .FirstOrDefaultAsync();
        if (row == null)
            return new NotFoundObjectResult("Potential not found.");

        var item = FinishDetail(row);
        item.OwnerName = (await OwnerNamesAsync([item.OwnerUserId])).GetValueOrDefault(item.OwnerUserId ?? "");
        item.StageChanges = await StageChangesAsync(id);
        item.Statuses = await StatusesAsync(id);
        item.Discussions = await DiscussionsAsync(id);
        item.Attachments = await AttachmentsAsync(id);
        await FillIsFollowingAsync([item], userId);
        return new OkObjectResult(item);
    }

    [Function("SetCrmFollow")]
    public async Task<IActionResult> SetFollowAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmpotentials/{id}/follow")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out var userId) is { } denied) return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, setFollowValidator);
        if (error != null) return error;

        if (!await db.Potentials.AnyAsync(p => p.PotentialId == id))
            return new NotFoundObjectResult("Potential not found.");

        var (systemDefault, personalDefault) = await FollowDefaultsAsync(userId);
        var defaultFollow = personalDefault ?? systemDefault;

        var existing = await db.CrmFollows.FirstOrDefaultAsync(f => f.PotentialId == id && f.UserId == userId);
        if (dto!.IsFollowing == defaultFollow)
        {
            // Matches the effective default again — no override needed, keep the table lean.
            if (existing != null)
                db.CrmFollows.Remove(existing);
        }
        else if (existing != null)
        {
            existing.IsFollowing = dto.IsFollowing;
        }
        else
        {
            db.CrmFollows.Add(new CrmFollow { PotentialId = id, UserId = userId, IsFollowing = dto.IsFollowing });
        }
        await db.SaveChangesAsync();
        return new OkObjectResult(new SetCrmFollowDto { IsFollowing = dto.IsFollowing });
    }

    [Function("CreateCrmPotential")]
    public async Task<IActionResult> CreatePotentialAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmpotentials")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out var userId, Constants.Roles.Editor) is { } denied)
            return denied;

        var relationshipTypes = await RelationshipTypesAsync();
        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(
            req,
            createPotentialValidator,
            ctx => ctx.RootContextData[ValidationContextKeys.AllowedRelationshipTypes] = relationshipTypes);
        if (error != null) return error;

        var linked = await ResolveLinksAsync(dto!);
        if (linked.Error != null) return linked.Error;

        var lostReasons = await LostReasonsAsync();
        var sources = await SourcesAsync();
        var pickProblem = CrmPickListRules.LostReasonProblem(linked.Stage!.Outcome, dto!.LostReason, lostReasons)
            ?? CrmPickListRules.SourceProblem(dto.Source, sources);
        if (pickProblem != null)
            return new BadRequestObjectResult(pickProblem);

        var now = DateTimeOffset.UtcNow;
        var expectedRevenue = dto!.ExpectedRevenue;
        if (expectedRevenue is null && !dto.ExpectedRevenueIsManual && await AutoCalculateEnabledAsync())
            expectedRevenue = CrmStageRules.ExpectedRevenue(dto.Amount, dto.Probability);
        var potential = new Potential
        {
            PotentialId = Guid.NewGuid().ToString(),
            Name = dto.Name.Trim(),
            Description = BlankToNull(dto.Description),
            CrmStageId = linked.Stage!.CrmStageId,
            Probability = dto.Probability,
            Amount = dto.Amount,
            ExpectedRevenue = expectedRevenue,
            ExpectedRevenueIsManual = dto.ExpectedRevenueIsManual,
            ExpectedCloseDate = AsDate(dto.ExpectedCloseDate),
            NextAction = BlankToNull(dto.NextAction),
            NextActionDue = string.IsNullOrWhiteSpace(dto.NextAction) ? null : AsDate(dto.NextActionDue),
            Source = CrmPickListRules.Canonical(dto.Source, sources),
            LostReason = CrmPickListRules.ResolveLostReason(linked.Stage.Outcome, dto.LostReason, lostReasons),
            ActualCloseDate = CrmStageRules.ResolveActualClose(true, linked.Stage.Outcome, AsDate(dto.ActualCloseDate), DateTime.UtcNow),
            OwnerUserId = userId,
            CreatedByUserId = userId,
            ModifiedByUserId = userId,
            OrganizationId = linked.OrganizationId,
            ContactId = linked.ContactId,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Potentials.Add(potential);
        await ApplyRelationshipAsync(linked.ContactId, dto.RelationshipType, relationshipTypes);
        await db.SaveChangesAsync();
        return new OkObjectResult(await LoadDetailAsync(potential.PotentialId, userId));
    }

    [Function("UpdateCrmPotential")]
    public async Task<IActionResult> UpdatePotentialAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmpotentials")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out var userId, Constants.Roles.Editor) is { } denied)
            return denied;

        var relationshipTypes = await RelationshipTypesAsync();
        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(
            req,
            updatePotentialValidator,
            ctx => ctx.RootContextData[ValidationContextKeys.AllowedRelationshipTypes] = relationshipTypes);
        if (error != null) return error;

        var potential = await db.Potentials.FirstOrDefaultAsync(p => p.PotentialId == dto!.PotentialId);
        if (potential == null)
            return new NotFoundObjectResult("Potential not found.");
        if (potential.IsArchived)
            return new BadRequestObjectResult("An archived potential can't be changed. Restore it first.");

        var linked = await ResolveLinksAsync(dto!);
        if (linked.Error != null) return linked.Error;

        var lostReasons = await LostReasonsAsync();
        var sources = await SourcesAsync();
        var pickProblem = CrmPickListRules.LostReasonProblem(linked.Stage!.Outcome, dto!.LostReason, lostReasons)
            ?? CrmPickListRules.SourceProblem(dto.Source, sources);
        if (pickProblem != null)
            return new BadRequestObjectResult(pickProblem);

        var previousOwnerUserId = potential.OwnerUserId;
        var previousOrganizationId = potential.OrganizationId;
        var previousContactId = potential.ContactId;
        var before = new PotentialChangeSnapshot(
            Name: potential.Name,
            Description: potential.Description,
            StageName: "",
            Probability: potential.Probability,
            Amount: potential.Amount,
            ExpectedRevenue: potential.ExpectedRevenue,
            ExpectedCloseDate: potential.ExpectedCloseDate,
            NextAction: potential.NextAction,
            NextActionDue: potential.NextActionDue,
            Source: potential.Source,
            LostReason: potential.LostReason,
            ActualCloseDate: potential.ActualCloseDate,
            OwnerName: "",
            OrganizationName: "",
            ContactName: "");

        var newOwnerId = BlankToNull(dto.OwnerUserId);
        if (newOwnerId != null && !string.Equals(newOwnerId, potential.OwnerUserId, StringComparison.Ordinal))
        {
            if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Manager) is { } notManager)
                return notManager;
            if (!await CrmUsersQuery().AnyAsync(user => user.Id == newOwnerId))
                return new BadRequestObjectResult("The owner must be an active user with a CRM role.");
            potential.OwnerUserId = newOwnerId;
        }

        var stageChanged = !string.Equals(potential.CrmStageId, linked.Stage!.CrmStageId, StringComparison.Ordinal);
        var previousStageId = potential.CrmStageId;
        potential.Name = dto!.Name.Trim();
        potential.Description = BlankToNull(dto.Description);
        potential.CrmStageId = linked.Stage.CrmStageId;
        potential.Probability = dto.Probability;
        potential.Amount = dto.Amount;
        potential.ExpectedRevenue = dto.ExpectedRevenue;
        potential.ExpectedRevenueIsManual = dto.ExpectedRevenueIsManual;
        potential.ExpectedCloseDate = AsDate(dto.ExpectedCloseDate);
        potential.NextAction = BlankToNull(dto.NextAction);
        potential.NextActionDue = string.IsNullOrWhiteSpace(dto.NextAction) ? null : AsDate(dto.NextActionDue);
        potential.Source = CrmPickListRules.Canonical(dto.Source, sources);
        potential.LostReason = CrmPickListRules.ResolveLostReason(linked.Stage.Outcome, dto.LostReason, lostReasons);
        potential.ActualCloseDate = CrmStageRules.ResolveActualClose(
            stageChanged, linked.Stage.Outcome, AsDate(dto.ActualCloseDate), DateTime.UtcNow);
        potential.OrganizationId = linked.OrganizationId;
        potential.ContactId = linked.ContactId;
        potential.ModifiedByUserId = userId;
        potential.UpdatedAt = DateTimeOffset.UtcNow;
        if (stageChanged)
        {
            var previousName = await db.CrmStages.AsNoTracking()
                .Where(stage => stage.CrmStageId == previousStageId)
                .Select(stage => stage.Name)
                .FirstOrDefaultAsync();
            db.PotentialStageChanges.Add(new PotentialStageChange
            {
                PotentialStageChangeId = Guid.NewGuid().ToString(),
                PotentialId = potential.PotentialId,
                FromStageName = previousName,
                ToStageName = linked.Stage.Name,
                ChangedAt = potential.UpdatedAt,
                ChangedByUserId = userId
            });
        }
        await ApplyRelationshipAsync(linked.ContactId, dto.RelationshipType, relationshipTypes);
        await db.SaveChangesAsync();

        var stageNames = await db.CrmStages.AsNoTracking()
            .Where(stage => stage.CrmStageId == previousStageId || stage.CrmStageId == potential.CrmStageId)
            .ToDictionaryAsync(stage => stage.CrmStageId, stage => stage.Name);
        var ownerNames = await OwnerNamesAsync([previousOwnerUserId, potential.OwnerUserId]);
        var orgIds = new[] { previousOrganizationId, potential.OrganizationId }
            .Where(orgId => orgId != null).Distinct().ToList();
        var orgNames = await db.Organizations.AsNoTracking()
            .Where(org => orgIds.Contains(org.OrganizationId))
            .ToDictionaryAsync(org => org.OrganizationId, org => org.Name);
        var contactIds = new[] { previousContactId, potential.ContactId }
            .Where(contactId => contactId != null).Distinct().ToList();
        var contactNames = await db.Contacts.AsNoTracking()
            .Where(contact => contactIds.Contains(contact.ContactId))
            .ToDictionaryAsync(contact => contact.ContactId, contact => contact.Name);

        var after = before with
        {
            Name = potential.Name,
            Description = potential.Description,
            StageName = stageNames.GetValueOrDefault(potential.CrmStageId, ""),
            Probability = potential.Probability,
            Amount = potential.Amount,
            ExpectedRevenue = potential.ExpectedRevenue,
            ExpectedCloseDate = potential.ExpectedCloseDate,
            NextAction = potential.NextAction,
            NextActionDue = potential.NextActionDue,
            Source = potential.Source,
            LostReason = potential.LostReason,
            ActualCloseDate = potential.ActualCloseDate,
            OwnerName = ownerNames.GetValueOrDefault(potential.OwnerUserId ?? "", ""),
            OrganizationName = orgNames.GetValueOrDefault(potential.OrganizationId ?? "", ""),
            ContactName = contactNames.GetValueOrDefault(potential.ContactId ?? "", "")
        };
        before = before with
        {
            StageName = stageNames.GetValueOrDefault(previousStageId, ""),
            OwnerName = ownerNames.GetValueOrDefault(previousOwnerUserId ?? "", ""),
            OrganizationName = orgNames.GetValueOrDefault(previousOrganizationId ?? "", ""),
            ContactName = contactNames.GetValueOrDefault(previousContactId ?? "", "")
        };
        var changes = CrmChangeNotifyRules.BuildChanges(before, after);
        var emailWarning = await NotifyPotentialChangedAsync(
            userId, potential.PotentialId, potential.Name, after.StageName,
            potential.OwnerUserId, previousOwnerUserId, changes);

        var detail = await LoadDetailAsync(potential.PotentialId, userId);
        detail.EmailWarning = emailWarning;
        return new OkObjectResult(detail);
    }

    [Function("ArchiveCrmPotential")]
    public async Task<IActionResult> ArchivePotentialAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmpotentials/{id}/archive")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out var userId, Constants.Roles.Manager) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, archiveValidator);
        if (error != null) return error;

        var potential = await db.Potentials.FirstOrDefaultAsync(p => p.PotentialId == id);
        if (potential == null)
            return new NotFoundObjectResult("Potential not found.");

        potential.IsArchived = dto!.IsArchived;
        potential.ModifiedByUserId = userId;
        potential.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return new OkObjectResult(new { potential.PotentialId, potential.IsArchived });
    }

    [Function("DeleteCrmPotential")]
    public async Task<IActionResult> DeletePotentialAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "crmpotentials/{id}")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Manager) is { } denied)
            return denied;

        var potential = await db.Potentials.FirstOrDefaultAsync(p => p.PotentialId == id);
        if (potential == null)
            return new NotFoundObjectResult("Potential not found.");

        var fileIds = await db.CrmAttachments.AsNoTracking()
            .Where(a => a.PotentialId == id && a.DriveFileId != "")
            .Select(a => a.DriveFileId)
            .ToListAsync();
        if (fileIds.Count > 0)
        {
            var access = await TryGetCrmDriveAsync();
            if (access.Error != null) return access.Error;
            foreach (var fileId in fileIds)
            {
                var deleted = await TryDeleteDriveFileAsync(access.Token!, fileId);
                if (deleted != null) return deleted;
            }
        }

        db.Potentials.Remove(potential);
        await db.SaveChangesAsync();
        return new NoContentResult();
    }

    [Function("CreateCrmContact")]
    public async Task<IActionResult> CreateContactAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmcontacts")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Editor) is { } denied)
            return denied;

        var contactTypesJson = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.ContactTypes)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        var allowedTypes = ContactTypeRules.Parse(contactTypesJson);
        var relationshipTypes = await RelationshipTypesAsync();
        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(
            req,
            createContactValidator,
            ctx =>
            {
                ctx.RootContextData[ValidationContextKeys.AllowedContactTypes] = allowedTypes;
                ctx.RootContextData[ValidationContextKeys.AllowedRelationshipTypes] = relationshipTypes;
                ctx.RootContextData[ValidationContextKeys.ContactTypeRequired] = false;
            });
        if (error != null) return error;

        if (string.IsNullOrWhiteSpace(dto!.OrganizationId))
            return new BadRequestObjectResult("Organization is required.");

        var orgExists = await db.Organizations.AnyAsync(o => o.OrganizationId == dto.OrganizationId);
        if (!orgExists)
            return new BadRequestObjectResult("Organization not found.");

        var requestedType = string.IsNullOrWhiteSpace(dto.ContactType)
            ? ContactTypeRules.DefaultForManualEntry(allowedTypes)
            : dto.ContactType;
        var requestedRelationship = string.IsNullOrWhiteSpace(dto.RelationshipType)
            ? CrmRelationshipTypeRules.DecisionMaker
            : dto.RelationshipType;
        var contact = new Contact
        {
            ContactId = Guid.NewGuid().ToString(),
            Name = dto.Name.Trim(),
            Title = BlankToNull(dto.Title),
            PhoneNumber = BlankToNull(dto.PhoneNumber),
            Email = BlankToNull(dto.Email),
            ContactType = ContactTypeRules.Normalize(requestedType, allowedTypes),
            RelationshipType = CrmRelationshipTypeRules.Canonical(requestedRelationship, relationshipTypes)
                ?? relationshipTypes.FirstOrDefault()?.Name,
            OrganizationId = dto.OrganizationId
        };
        db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        return new OkObjectResult(new ContactDto
        {
            ContactId = contact.ContactId,
            Name = contact.Name,
            Title = contact.Title,
            PhoneNumber = contact.PhoneNumber,
            Email = contact.Email,
            ContactType = contact.ContactType,
            RelationshipType = contact.RelationshipType,
            OrganizationId = contact.OrganizationId
        });
    }

    private async Task<PotentialDetailDto> LoadDetailAsync(string potentialId, string userId)
    {
        var item = FinishDetail(await ProjectDetail(db.Potentials.AsNoTracking().Where(p => p.PotentialId == potentialId)).FirstAsync());
        item.OwnerName = (await OwnerNamesAsync([item.OwnerUserId])).GetValueOrDefault(item.OwnerUserId ?? "");
        item.StageChanges = await StageChangesAsync(potentialId);
        await FillIsFollowingAsync([item], userId);
        return item;
    }

    /// <summary>Sets LastActivityAt (the projection leaves the last edit time there) from statuses, discussion and attachments.</summary>
    private async Task FillLastActivityAsync(List<PotentialListItemDto> items)
    {
        var ids = items.Select(item => item.PotentialId).ToList();
        if (ids.Count == 0)
            return;

        var statusTimes = await db.PotentialStatuses.AsNoTracking()
            .Where(status => ids.Contains(status.PotentialId))
            .GroupBy(status => status.PotentialId)
            .Select(group => new { Id = group.Key, At = group.Max(status => status.CreatedAt) })
            .ToDictionaryAsync(row => row.Id, row => row.At);
        var noteTimes = await db.CrmDiscussions.AsNoTracking()
            .Where(note => ids.Contains(note.PotentialId))
            .GroupBy(note => note.PotentialId)
            .Select(group => new { Id = group.Key, At = group.Max(note => note.CreatedAt) })
            .ToDictionaryAsync(row => row.Id, row => row.At);
        var fileTimes = await db.CrmAttachments.AsNoTracking()
            .Where(file => ids.Contains(file.PotentialId))
            .GroupBy(file => file.PotentialId)
            .Select(group => new { Id = group.Key, At = group.Max(file => file.UploadedAt) })
            .ToDictionaryAsync(row => row.Id, row => row.At);

        foreach (var item in items)
        {
            item.LastActivityAt = CrmStaleRules.LastActivity(
                item.LastActivityAt,
                statusTimes.TryGetValue(item.PotentialId, out var statusAt) ? statusAt : null,
                noteTimes.TryGetValue(item.PotentialId, out var noteAt) ? noteAt : null,
                fileTimes.TryGetValue(item.PotentialId, out var fileAt) ? fileAt : null);
        }
    }

    /// <summary>The two non-per-item layers of the effective follow default for one user.</summary>
    private async Task<(bool SystemDefault, bool? PersonalDefault)> FollowDefaultsAsync(string userId)
    {
        var systemDefaultValue = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.CrmFollowSystemDefault)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        var personalDefault = await db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == userId)
            .Select(s => (bool?)s.CrmFollowPersonalDefault)
            .FirstOrDefaultAsync();
        return (CrmFollowRules.IsSystemDefault(systemDefaultValue), personalDefault);
    }

    /// <summary>Sets IsFollowing to the requesting user's effective follow state for each item.</summary>
    private async Task FillIsFollowingAsync(IReadOnlyCollection<PotentialListItemDto> items, string userId)
    {
        if (items.Count == 0)
            return;

        var (systemDefault, personalDefault) = await FollowDefaultsAsync(userId);
        var ids = items.Select(item => item.PotentialId).ToList();
        var overrides = await db.CrmFollows.AsNoTracking()
            .Where(f => f.UserId == userId && ids.Contains(f.PotentialId))
            .ToDictionaryAsync(f => f.PotentialId, f => f.IsFollowing);

        foreach (var item in items)
            item.IsFollowing = CrmFollowRules.EffectiveFollow(
                systemDefault, personalDefault, overrides.TryGetValue(item.PotentialId, out var o) ? o : null);
    }

    /// <summary>Potentials the user effectively follows, narrowed from the given query.</summary>
    private async Task<IQueryable<Potential>> FollowingOnlyAsync(IQueryable<Potential> rows, string userId)
    {
        var (systemDefault, personalDefault) = await FollowDefaultsAsync(userId);
        var defaultFollow = personalDefault ?? systemDefault;
        return
            from p in rows
            join f in db.CrmFollows.AsNoTracking() on new { p.PotentialId, UserId = userId } equals new { f.PotentialId, f.UserId } into followed
            from f in followed.DefaultIfEmpty()
            where f != null ? f.IsFollowing : defaultFollow
            select p;
    }

    private async Task<Dictionary<string, string>> OwnerNamesAsync(IEnumerable<string?> userIds)
    {
        var ids = userIds.Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<string, string>();
        var users = await db.Users.AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.FirstName, user.LastName, user.Email })
            .ToListAsync();
        return users.ToDictionary(user => user.Id, user => UserDisplayNameRules.Resolve(user.FirstName, user.LastName, user.Email));
    }

    private async Task<(CrmStage? Stage, string? OrganizationId, string? ContactId, IActionResult? Error)> ResolveLinksAsync(
        CreatePotentialDto dto)
    {
        var stage = await db.CrmStages.AsNoTracking().FirstOrDefaultAsync(s => s.CrmStageId == dto.CrmStageId);
        if (stage == null)
            return (null, null, null, new BadRequestObjectResult("Stage not found."));

        var organizationId = BlankToNull(dto.OrganizationId);
        var contactId = BlankToNull(dto.ContactId);
        if (organizationId != null)
        {
            var orgExists = await db.Organizations.AnyAsync(o => o.OrganizationId == organizationId);
            if (!orgExists)
                return (stage, null, null, new BadRequestObjectResult("Organization not found."));
        }

        if (contactId != null)
        {
            var contact = await db.Contacts.AsNoTracking()
                .Where(c => c.ContactId == contactId)
                .Select(c => new { c.OrganizationId })
                .FirstOrDefaultAsync();
            if (contact == null)
                return (stage, null, null, new BadRequestObjectResult("Contact not found."));
            if (organizationId != null && contact.OrganizationId != null && contact.OrganizationId != organizationId)
                return (stage, null, null, new BadRequestObjectResult("Contact is not in that organization."));
            organizationId ??= contact.OrganizationId;
        }

        if (organizationId != null && contactId == null)
            return (stage, organizationId, null, new BadRequestObjectResult("Contact is required."));

        return (stage, organizationId, contactId, null);
    }

    private async Task ApplyRelationshipAsync(
        string? contactId,
        string? relationshipType,
        IReadOnlyList<CrmRelationshipType> allowed)
    {
        if (contactId == null || relationshipType == null)
            return;
        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.ContactId == contactId);
        if (contact == null)
            return;
        contact.RelationshipType = CrmRelationshipTypeRules.Canonical(relationshipType, allowed);
    }

    private IQueryable<PotentialListItemDto> ProjectList(IQueryable<Potential> rows) =>
        from p in rows
        join stage in db.CrmStages.AsNoTracking() on p.CrmStageId equals stage.CrmStageId
        join org in db.Organizations.AsNoTracking() on p.OrganizationId equals org.OrganizationId into orgs
        from org in orgs.DefaultIfEmpty()
        join contact in db.Contacts.AsNoTracking() on p.ContactId equals contact.ContactId into contacts
        from contact in contacts.DefaultIfEmpty()
        select new PotentialListItemDto
        {
            PotentialId = p.PotentialId,
            Name = p.Name,
            OrganizationId = p.OrganizationId,
            OrganizationName = org != null ? org.Name : null,
            ContactId = p.ContactId,
            ContactName = contact != null ? contact.Name : null,
            CrmStageId = p.CrmStageId,
            StageName = stage.Name,
            StageOutcome = stage.Outcome,
            Probability = p.Probability,
            Amount = p.Amount,
            ExpectedRevenue = p.ExpectedRevenue,
            ExpectedRevenueIsManual = p.ExpectedRevenueIsManual,
            ExpectedCloseDate = p.ExpectedCloseDate,
            NextAction = p.NextAction,
            NextActionDue = p.NextActionDue,
            Source = p.Source,
            LostReason = p.LostReason,
            OwnerUserId = p.OwnerUserId,
            LastActivityAt = p.UpdatedAt,
            IsArchived = p.IsArchived
        };

    private IQueryable<DetailNameRow> ProjectDetail(IQueryable<Potential> rows) =>
        from p in rows
        join stage in db.CrmStages.AsNoTracking() on p.CrmStageId equals stage.CrmStageId
        join org in db.Organizations.AsNoTracking() on p.OrganizationId equals org.OrganizationId into orgs
        from org in orgs.DefaultIfEmpty()
        join contact in db.Contacts.AsNoTracking() on p.ContactId equals contact.ContactId into contacts
        from contact in contacts.DefaultIfEmpty()
        join created in db.Users.AsNoTracking() on p.CreatedByUserId equals created.Id into createdUsers
        from created in createdUsers.DefaultIfEmpty()
        join modified in db.Users.AsNoTracking() on p.ModifiedByUserId equals modified.Id into modifiedUsers
        from modified in modifiedUsers.DefaultIfEmpty()
        select new DetailNameRow
        {
            Item = new PotentialDetailDto
            {
                PotentialId = p.PotentialId,
                Name = p.Name,
                Description = p.Description,
                OrganizationId = p.OrganizationId,
                OrganizationName = org != null ? org.Name : null,
                ContactId = p.ContactId,
                ContactName = contact != null ? contact.Name : null,
                RelationshipType = contact != null ? contact.RelationshipType : null,
                CrmStageId = p.CrmStageId,
                StageName = stage.Name,
                StageOutcome = stage.Outcome,
                Probability = p.Probability,
                Amount = p.Amount,
                ExpectedRevenue = p.ExpectedRevenue,
                ExpectedRevenueIsManual = p.ExpectedRevenueIsManual,
                ExpectedCloseDate = p.ExpectedCloseDate,
                ActualCloseDate = p.ActualCloseDate,
                NextAction = p.NextAction,
                NextActionDue = p.NextActionDue,
                Source = p.Source,
                LostReason = p.LostReason,
                OwnerUserId = p.OwnerUserId,
                IsArchived = p.IsArchived,
                CreatedAt = p.CreatedAt,
                UpdatedAt = p.UpdatedAt
            },
            CreatedPresent = created != null,
            CreatedFirst = created != null ? created.FirstName : null,
            CreatedLast = created != null ? created.LastName : null,
            CreatedEmail = created != null ? created.Email : null,
            ModifiedPresent = modified != null,
            ModifiedFirst = modified != null ? modified.FirstName : null,
            ModifiedLast = modified != null ? modified.LastName : null,
            ModifiedEmail = modified != null ? modified.Email : null
        };

    private static PotentialDetailDto FinishDetail(DetailNameRow row)
    {
        row.Item.CreatedByName = DisplayName(row.CreatedPresent, row.CreatedFirst, row.CreatedLast, row.CreatedEmail);
        row.Item.ModifiedByName = DisplayName(row.ModifiedPresent, row.ModifiedFirst, row.ModifiedLast, row.ModifiedEmail);
        return row.Item;
    }

    private static string? DisplayName(bool present, string? first, string? last, string? email) =>
        present ? UserDisplayNameRules.Resolve(first, last, email) : null;

    private async Task<List<PotentialStageChangeDto>> StageChangesAsync(string potentialId)
    {
        var rows = await db.PotentialStageChanges.AsNoTracking()
            .Where(change => change.PotentialId == potentialId)
            .OrderByDescending(change => change.ChangedAt)
            .ToListAsync();
        var names = await OwnerNamesAsync(rows.Select(row => row.ChangedByUserId));
        return rows.Select(row => new PotentialStageChangeDto
        {
            FromStageName = row.FromStageName,
            ToStageName = row.ToStageName,
            ChangedAt = row.ChangedAt,
            ChangedByName = row.ChangedByUserId != null && names.TryGetValue(row.ChangedByUserId, out var name) ? name : null
        }).ToList();
    }

    private async Task<List<PotentialStatusDto>> StatusesAsync(string potentialId)
    {
        var rows = await (
            from status in db.PotentialStatuses.AsNoTracking()
            where status.PotentialId == potentialId
            join stage in db.CrmStages.AsNoTracking() on status.CrmStageId equals stage.CrmStageId
            join user in db.Users.AsNoTracking() on status.CreatedByUserId equals user.Id into users
            from user in users.DefaultIfEmpty()
            orderby status.StatusDate descending, status.CreatedAt descending
            select new StatusNameRow
            {
                Item = new PotentialStatusDto
                {
                    PotentialStatusId = status.PotentialStatusId,
                    PotentialId = status.PotentialId,
                    CrmStageId = status.CrmStageId,
                    StageName = stage.Name,
                    StatusDate = status.StatusDate,
                    Body = status.Body,
                    CreatedAt = status.CreatedAt
                },
                Present = user != null,
                First = user != null ? user.FirstName : null,
                Last = user != null ? user.LastName : null,
                Email = user != null ? user.Email : null
            }).ToListAsync();
        foreach (var row in rows)
            row.Item.CreatedByName = DisplayName(row.Present, row.First, row.Last, row.Email);
        return rows.Select(row => row.Item).ToList();
    }

    private async Task<List<CrmDiscussionDto>> DiscussionsAsync(string potentialId)
    {
        var rows = await (
            from note in db.CrmDiscussions.AsNoTracking()
            where note.PotentialId == potentialId
            join stage in db.CrmStages.AsNoTracking() on note.CrmStageId equals stage.CrmStageId
            join user in db.Users.AsNoTracking() on note.AuthorUserId equals user.Id into users
            from user in users.DefaultIfEmpty()
            orderby note.CreatedAt descending
            select new DiscussionNameRow
            {
                Item = new CrmDiscussionDto
                {
                    CrmDiscussionId = note.CrmDiscussionId,
                    PotentialId = note.PotentialId,
                    CrmStageId = note.CrmStageId,
                    StageName = stage.Name,
                    Message = note.Message,
                    CreatedAt = note.CreatedAt,
                    ParentCrmDiscussionId = note.ParentCrmDiscussionId,
                    NeedsAttention = note.NeedsAttention
                },
                Present = user != null,
                First = user != null ? user.FirstName : null,
                Last = user != null ? user.LastName : null,
                Email = user != null ? user.Email : null
            }).ToListAsync();
        foreach (var row in rows)
            row.Item.AuthorName = DisplayName(row.Present, row.First, row.Last, row.Email);

        var discussionIds = rows.Select(row => row.Item.CrmDiscussionId).ToList();
        var mentions = await (
            from mention in db.CrmDiscussionMentions.AsNoTracking()
            where discussionIds.Contains(mention.CrmDiscussionId)
            join user in db.Users.AsNoTracking() on mention.UserId equals user.Id
            select new { mention.CrmDiscussionId, mention.UserId, mention.ViewedAt, user.FirstName, user.LastName, user.Email })
            .ToListAsync();
        var mentionsByDiscussion = mentions
            .GroupBy(m => m.CrmDiscussionId)
            .ToDictionary(g => g.Key, g => g.Select(m => new CrmDiscussionMentionDto
            {
                UserId = m.UserId,
                Name = UserDisplayNameRules.Resolve(m.FirstName, m.LastName, m.Email),
                ViewedAt = m.ViewedAt
            }).ToList());
        foreach (var row in rows)
            row.Item.Mentions = mentionsByDiscussion.GetValueOrDefault(row.Item.CrmDiscussionId, new());

        return rows.Select(row => row.Item).ToList();
    }

    private async Task<List<CrmAttachmentDto>> AttachmentsAsync(string potentialId)
    {
        var rows = await (
            from file in db.CrmAttachments.AsNoTracking()
            where file.PotentialId == potentialId
            join stage in db.CrmStages.AsNoTracking() on file.CrmStageId equals stage.CrmStageId
            join user in db.Users.AsNoTracking() on file.UploadedByUserId equals user.Id into users
            from user in users.DefaultIfEmpty()
            orderby file.UploadedAt descending
            select new AttachmentNameRow
            {
                Item = new CrmAttachmentDto
                {
                    CrmAttachmentId = file.CrmAttachmentId,
                    PotentialId = file.PotentialId,
                    CrmStageId = file.CrmStageId,
                    StageName = stage.Name,
                    OriginalFileName = file.OriginalFileName,
                    MimeType = file.MimeType,
                    SizeBytes = file.SizeBytes,
                    UploadedAt = file.UploadedAt
                },
                Present = user != null,
                First = user != null ? user.FirstName : null,
                Last = user != null ? user.LastName : null,
                Email = user != null ? user.Email : null
            }).ToListAsync();
        foreach (var row in rows)
            row.Item.UploadedByName = DisplayName(row.Present, row.First, row.Last, row.Email);
        return rows.Select(row => row.Item).ToList();
    }

    private sealed class DetailNameRow
    {
        public PotentialDetailDto Item { get; set; } = new();
        public bool CreatedPresent { get; set; }
        public string? CreatedFirst { get; set; }
        public string? CreatedLast { get; set; }
        public string? CreatedEmail { get; set; }
        public bool ModifiedPresent { get; set; }
        public string? ModifiedFirst { get; set; }
        public string? ModifiedLast { get; set; }
        public string? ModifiedEmail { get; set; }
    }

    private sealed class StatusNameRow
    {
        public PotentialStatusDto Item { get; set; } = new();
        public bool Present { get; set; }
        public string? First { get; set; }
        public string? Last { get; set; }
        public string? Email { get; set; }
    }

    private sealed class DiscussionNameRow
    {
        public CrmDiscussionDto Item { get; set; } = new();
        public bool Present { get; set; }
        public string? First { get; set; }
        public string? Last { get; set; }
        public string? Email { get; set; }
    }

    private sealed class AttachmentNameRow
    {
        public CrmAttachmentDto Item { get; set; } = new();
        public bool Present { get; set; }
        public string? First { get; set; }
        public string? Last { get; set; }
        public string? Email { get; set; }
    }

    private Task<IReadOnlyList<string>> LostReasonsAsync() =>
        PickListAsync(Constants.SettingKeys.CrmLostReasons, CrmPickListRules.DefaultLostReasons);

    private Task<IReadOnlyList<string>> SourcesAsync() =>
        PickListAsync(Constants.SettingKeys.CrmSources, CrmPickListRules.DefaultSources);

    private async Task<IReadOnlyList<string>> PickListAsync(string settingKey, IReadOnlyList<string> defaults)
    {
        var json = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == settingKey)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        return CrmPickListRules.Parse(json, defaults);
    }

    private async Task<IReadOnlyList<CrmRelationshipType>> RelationshipTypesAsync()
    {
        var json = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.CrmRelationshipTypes)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        return CrmRelationshipTypeRules.Parse(json);
    }

    private async Task<(string? Token, string? FolderId, IActionResult? Error)> TryGetCrmDriveAsync()
    {
        var cred = await db.AppDriveCredentials.AsNoTracking()
            .FirstOrDefaultAsync(c => c.AppDriveCredentialId == AppDriveLayoutRules.CredentialId);
        if (cred == null || string.IsNullOrEmpty(cred.EncryptedRefreshToken))
            return (null, null, new ObjectResult(AppDriveLayoutRules.NotConnectedMessage) { StatusCode = 409 });

        var folder = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.CrmDriveParentFolderId)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        var folderId = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        if (string.IsNullOrEmpty(folderId))
            return (null, null, new ObjectResult("CRM folder is missing. Open App Settings and click Ensure folders.") { StatusCode = 409 });

        return (cred.EncryptedRefreshToken, folderId, null);
    }

    private async Task<IActionResult?> TryDeleteDriveFileAsync(string token, string fileId)
    {
        try
        {
            await drive.DeleteFileAsync(token, fileId);
            return null;
        }
        catch (Google.GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception)
        {
            return new ObjectResult("A Drive file could not be removed.") { StatusCode = 409 };
        }
    }

    private async Task UpsertSettingAsync(string key, string value, string description)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key);
        if (row == null)
        {
            db.AppSettings.Add(new AppSetting { Key = key, Value = value, Description = description });
            return;
        }

        row.Value = value;
    }

    private static OkObjectResult Page<T>(List<T> items, int total, int pageSize, int page)
    {
        var totalPages = pageSize == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize);
        return new OkObjectResult(new PagedResponse<T>
        {
            Items = items,
            TotalCount = total,
            PageSize = pageSize,
            CurrentPage = page,
            TotalPages = totalPages,
            HasNext = page < totalPages,
            HasPrevious = page > 1
        });
    }

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DateTime? AsDate(DateTime? value) =>
        value.HasValue ? value.Value.Date : null;
}
