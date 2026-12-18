using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Shared.Constants;
using My.Shared.Dtos.Contact;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using My.Shared.Validation;

namespace My.Functions;

public partial class CrmFunctions
{
    /// <summary>
    /// Sets or clears the next action on a potential without opening the full form.
    /// Both fields blank clears it.
    /// </summary>
    [Function("SetCrmPotentialNextAction")]
    public async Task<IActionResult> SetNextActionAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmpotentials/{id}/next-action")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out var userId, Constants.Roles.Editor) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, setNextActionValidator);
        if (error != null) return error;

        var potential = await db.Potentials.FirstOrDefaultAsync(p => p.PotentialId == id);
        if (potential == null)
            return new NotFoundObjectResult("Potential not found.");
        if (potential.IsArchived)
            return new BadRequestObjectResult("An archived potential can't be changed.");

        var text = BlankToNull(dto!.NextAction);
        potential.NextAction = text;
        potential.NextActionDue = text == null ? null : dto.NextActionDue?.Date;
        potential.ModifiedByUserId = userId;
        potential.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        return new OkObjectResult(await LoadDetailAsync(potential.PotentialId, userId));
    }

    /// <summary>
    /// Moves several potentials to one stage and/or gives them one owner. Stage moves need an Editor.
    /// Changing the owner needs a Manager. Archived, missing and already-there potentials are skipped.
    /// </summary>
    [Function("BulkUpdateCrmPotentials")]
    public async Task<IActionResult> BulkUpdatePotentialsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmpotentialsbulk")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out var userId, Constants.Roles.Editor) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, bulkUpdateValidator);
        if (error != null) return error;

        var newOwnerId = BlankToNull(dto!.OwnerUserId);
        if (newOwnerId != null)
        {
            if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Manager) is { } notManager)
                return notManager;
            if (!await CrmUsersQuery().AnyAsync(user => user.Id == newOwnerId))
                return new BadRequestObjectResult("The owner must be an active user with a CRM role.");
        }

        CrmStage? stage = null;
        var lostReasons = await LostReasonsAsync();
        if (!string.IsNullOrWhiteSpace(dto.CrmStageId))
        {
            stage = await db.CrmStages.AsNoTracking().FirstOrDefaultAsync(s => s.CrmStageId == dto.CrmStageId);
            if (stage == null)
                return new BadRequestObjectResult("Stage not found.");
            var problem = CrmPickListRules.LostReasonProblem(stage.Outcome, dto.LostReason, lostReasons);
            if (problem != null)
                return new BadRequestObjectResult(problem);
        }

        var ids = dto.PotentialIds.Distinct(StringComparer.Ordinal).ToList();
        var potentials = await db.Potentials.Where(p => ids.Contains(p.PotentialId)).ToListAsync();
        var stageNames = await db.CrmStages.AsNoTracking().ToDictionaryAsync(s => s.CrmStageId, s => s.Name);
        var autoCalculateEnabled = stage != null && await AutoCalculateEnabledAsync();

        // One query for every selected potential, instead of two per potential.
        var billingBlocked = stage != null
            ? await BillingBlockedIdsAsync(potentials.Select(p => p.PotentialId).ToList(), stage)
            : new HashSet<string>(StringComparer.Ordinal);

        var now = DateTimeOffset.UtcNow;
        var updated = 0;
        var blockedCount = 0;
        var notifications = new List<(Potential Potential, PotentialChangeSnapshot Before, string? PreviousOwnerId, string? PreviousStageName)>();
        foreach (var potential in potentials)
        {
            if (potential.IsArchived)
                continue;

            var changed = false;
            var previousStageName = stageNames.GetValueOrDefault(potential.CrmStageId);
            var before = MoveSnapshot(potential, previousStageName ?? "", null);
            var previousOwnerId = potential.OwnerUserId;
            if (stage != null && CrmBoardRules.IsMove(potential.CrmStageId, stage.CrmStageId)
                && billingBlocked.Contains(potential.PotentialId))
            {
                // Not ready for billing: leave this one where it is. It is counted as skipped.
                blockedCount++;
            }
            else if (stage != null && CrmBoardRules.IsMove(potential.CrmStageId, stage.CrmStageId))
            {
                ApplyStageMove(potential, stage, dto.LostReason, lostReasons,
                    previousStageName, userId, now, autoCalculateEnabled);
                changed = true;
            }

            if (newOwnerId != null && !string.Equals(potential.OwnerUserId, newOwnerId, StringComparison.Ordinal))
            {
                potential.OwnerUserId = newOwnerId;
                changed = true;
            }

            if (!changed)
                continue;
            potential.ModifiedByUserId = userId;
            potential.UpdatedAt = now;
            updated++;
            notifications.Add((potential, before, previousOwnerId, previousStageName));
        }

        await db.SaveChangesAsync();

        // Same notifications as the edit form: the new owner and followers hear about each change.
        if (notifications.Count > 0)
        {
            var ownerNames = await OwnerNamesAsync(notifications.Select(n => n.PreviousOwnerId).Append(newOwnerId));
            foreach (var (potential, before, previousOwnerId, previousStageName) in notifications)
            {
                var ownerChanged = !string.Equals(previousOwnerId, potential.OwnerUserId, StringComparison.Ordinal);
                var stageName = stageNames.GetValueOrDefault(potential.CrmStageId) ?? "";
                var after = MoveSnapshot(potential, stageName, ownerNames.GetValueOrDefault(potential.OwnerUserId ?? "", ""));
                var changes = CrmChangeNotifyRules.BuildChanges(
                    before with { OwnerName = ownerNames.GetValueOrDefault(previousOwnerId ?? "", "") }, after);
                await NotifyPotentialChangedAsync(
                    userId, potential.PotentialId, potential.Name, stageName, potential.OwnerUserId, ownerChanged, changes);
            }
        }

        return new OkObjectResult(new BulkPotentialsResultDto
        {
            Updated = updated,
            Skipped = ids.Count - updated,
            BillingBlocked = blockedCount
        });
    }

    /// <summary>The fields a stage move or an owner change can alter, for the change-notification diff.</summary>
    private static PotentialChangeSnapshot MoveSnapshot(Potential potential, string stageName, string? ownerName) => new(
        potential.Name, potential.Description, stageName, potential.Probability, potential.Amount,
        potential.ExpectedRevenue, potential.ExpectedCloseDate, potential.NextAction, potential.NextActionDue,
        potential.Source, potential.LostReason, potential.ActualCloseDate, ownerName, null, null);

    /// <summary>
    /// Ids that cannot move into this stage because they are not ready for billing. Only a Billable stage
    /// needs readiness; a Manager override counts as ready. One query for all ids.
    /// </summary>
    private async Task<HashSet<string>> BillingBlockedIdsAsync(IReadOnlyList<string> potentialIds, CrmStage stage)
    {
        var blocked = new HashSet<string>(StringComparer.Ordinal);
        if (!string.Equals(stage.Outcome, CrmStageRules.Billable, StringComparison.Ordinal) || potentialIds.Count == 0)
            return blocked;

        var profiles = await db.BillingProfiles.AsNoTracking()
            .Where(p => potentialIds.Contains(p.PotentialId))
            .Select(p => new
            {
                p.PotentialId,
                p.PoNumber,
                p.InvoicingMethod,
                p.BillableContactName,
                p.BillableContactEmail,
                p.ReadinessOverride,
                HasAgreement = p.Documents.Any(d => d.Kind == BillingReadinessRules.KindAgreement),
                HasPo = p.Documents.Any(d => d.Kind == BillingReadinessRules.KindPurchaseOrder)
            })
            .ToDictionaryAsync(p => p.PotentialId, StringComparer.Ordinal);

        foreach (var id in potentialIds)
        {
            profiles.TryGetValue(id, out var profile);
            if (profile?.ReadinessOverride == true)
                continue;
            var conditions = BillingReadinessRules.Evaluate(
                profile?.PoNumber, profile?.InvoicingMethod, profile?.BillableContactName, profile?.BillableContactEmail,
                profile?.HasAgreement ?? false, profile?.HasPo ?? false).ToList();
            if (!BillingReadinessRules.IsReady(conditions))
                blocked.Add(id);
        }
        return blocked;
    }

    /// <summary>Edits a contact from the potential page. Only the fields the CRM form shows.</summary>
    [Function("UpdateCrmContact")]
    public async Task<IActionResult> UpdateContactAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmcontacts")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out _, Constants.Roles.Editor) is { } denied)
            return denied;
        if (!CrmContactRules.CanEdit(principal))
        {
            return new ObjectResult("Edit this contact from Organizations.")
            {
                StatusCode = 403
            };
        }

        var contactTypesJson = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.ContactTypes)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        var allowedTypes = ContactTypeRules.Parse(contactTypesJson);
        var relationshipTypes = await RelationshipTypesAsync();
        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(
            req,
            updateContactValidator,
            ctx =>
            {
                ctx.RootContextData[ValidationContextKeys.AllowedContactTypes] = allowedTypes;
                ctx.RootContextData[ValidationContextKeys.AllowedRelationshipTypes] = relationshipTypes;
                ctx.RootContextData[ValidationContextKeys.ContactTypeRequired] = false;
            });
        if (error != null) return error;

        var contact = await db.Contacts.FirstOrDefaultAsync(c => c.ContactId == dto!.ContactId);
        if (contact == null)
            return new NotFoundObjectResult("Contact not found.");

        contact.Name = dto!.Name.Trim();
        contact.Title = BlankToNull(dto.Title);
        contact.PhoneNumber = BlankToNull(dto.PhoneNumber);
        contact.Email = BlankToNull(dto.Email);
        if (!string.IsNullOrWhiteSpace(dto.ContactType))
            contact.ContactType = ContactTypeRules.Normalize(dto.ContactType, allowedTypes);
        if (!string.IsNullOrWhiteSpace(dto.RelationshipType))
            contact.RelationshipType = CrmRelationshipTypeRules.Canonical(dto.RelationshipType, relationshipTypes)
                ?? contact.RelationshipType;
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

    /// <summary>The stage move shared by the board and the bulk update.</summary>
    private void ApplyStageMove(
        Potential potential,
        CrmStage stage,
        string? lostReason,
        IReadOnlyList<string> lostReasons,
        string? previousStageName,
        string? userId,
        DateTimeOffset now,
        bool autoCalculateEnabled)
    {
        potential.CrmStageId = stage.CrmStageId;
        potential.Probability = stage.DefaultProbability;
        potential.ExpectedRevenue = CrmStageRules.ResolveExpectedRevenue(
            potential.ExpectedRevenue, potential.Amount, potential.Probability,
            potential.ExpectedRevenueIsManual, autoCalculateEnabled);
        potential.LostReason = CrmPickListRules.ResolveLostReason(stage.Outcome, lostReason, lostReasons);
        potential.ActualCloseDate = CrmStageRules.ResolveActualCloseOnMove(stage.Outcome, potential.ActualCloseDate, now.UtcDateTime);
        potential.ModifiedByUserId = userId;
        potential.UpdatedAt = now;
        db.PotentialStageChanges.Add(new PotentialStageChange
        {
            PotentialStageChangeId = Guid.NewGuid().ToString(),
            PotentialId = potential.PotentialId,
            FromStageName = previousStageName,
            ToStageName = stage.Name,
            ChangedAt = now,
            ChangedByUserId = userId
        });
    }
}
