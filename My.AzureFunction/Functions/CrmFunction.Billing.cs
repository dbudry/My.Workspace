using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using My.DAL.Models;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Shared.Constants;
using My.Shared.Dtos.Billing;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;

namespace My.Functions;

/// <summary>
/// Billing details for a potential: readiness inputs, agreement and PO files, and the billing schedule.
/// Billing uses the CRM roles for now (<see cref="AuthGates.RequireBillingAccess"/>). Files go in the CRM Drive folder.
/// </summary>
public partial class CrmFunctions
{
    [Function("GetCrmBilling")]
    public async Task<IActionResult> GetBillingAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmpotentials/{id}/billing")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingRead(principal, out _) is { } denied) return denied;

        var billing = await LoadBillingAsync(id);
        return billing == null ? new NotFoundObjectResult("Potential not found.") : new OkObjectResult(billing);
    }

    [Function("SaveCrmBilling")]
    public async Task<IActionResult> SaveBillingAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmpotentials/{id}/billing")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingAccess(principal, out var userId) is { } denied) return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, saveBillingProfileValidator);
        if (error != null) return error;

        var (profile, problem) = await BillingProfileForEditAsync(id, userId);
        if (problem != null) return problem;

        var methods = await InvoicingMethodsAsync();
        var method = CrmPickListRules.Canonical(dto!.InvoicingMethod, methods);
        if (!string.IsNullOrWhiteSpace(dto.InvoicingMethod) && method == null)
            return new BadRequestObjectResult("Choose an invoicing method from the list.");

        var lockProblem = await BillableStaysReadyProblemAsync(id, (dto.PoNumber, method, dto.BillableContactName, dto.BillableContactEmail), null);
        if (lockProblem != null)
            return new ObjectResult(lockProblem) { StatusCode = 409 };

        profile!.PoNumber = BlankToNull(dto.PoNumber);
        profile.InvoicingMethod = method;
        profile.BillableContactName = BlankToNull(dto.BillableContactName);
        profile.BillableContactEmail = BlankToNull(dto.BillableContactEmail);
        profile.BillableContactPhone = BlankToNull(dto.BillableContactPhone);
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        profile.UpdatedByUserId = userId;
        await db.SaveChangesAsync();
        return new OkObjectResult(await LoadBillingAsync(id));
    }

    /// <summary>
    /// Removes the whole billing record: details, override, schedule and the files in Drive. Managers only.
    /// A potential in a Billable stage keeps its billing record until it is moved out.
    /// </summary>
    [Function("DeleteCrmBilling")]
    public async Task<IActionResult> DeleteBillingAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "crmpotentials/{id}/billing")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingAccess(principal, out _, Constants.Roles.Manager) is { } denied) return denied;

        var outcome = await db.Potentials.AsNoTracking()
            .Where(p => p.PotentialId == id)
            .Select(p => p.Stage!.Outcome)
            .FirstOrDefaultAsync();
        if (string.Equals(outcome, CrmStageRules.Billable, StringComparison.Ordinal))
            return new ObjectResult("Move the potential out of its Billable stage before removing its billing record.") { StatusCode = 409 };

        var profile = await db.BillingProfiles
            .Include(p => p.Documents)
            .Include(p => p.ScheduleItems)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.PotentialId == id);
        if (profile == null)
            return new OkObjectResult(await LoadBillingAsync(id));

        var fileIds = profile.Documents.Select(d => d.DriveFileId).Where(fileId => !string.IsNullOrEmpty(fileId)).ToList();
        string? driveToken = null;
        if (fileIds.Count > 0)
        {
            var access = await TryGetCrmDriveAsync();
            if (access.Error != null) return access.Error;
            driveToken = access.Token;
        }

        // Rows first, then the files: a Drive failure can only leave an unreferenced file behind,
        // never a record that still counts as a document whose file is gone.
        db.BillingProfiles.Remove(profile);
        await db.SaveChangesAsync();
        if (driveToken != null)
            await RemoveDriveFilesAfterDeleteAsync(driveToken, fileIds);
        return new OkObjectResult(await LoadBillingAsync(id));
    }

    /// <summary>
    /// A CRM Manager lets a potential count as billable without meeting the readiness conditions
    /// (for example imported history that has no documents). Managers only.
    /// </summary>
    [Function("SaveCrmBillingOverride")]
    public async Task<IActionResult> SaveBillingOverrideAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmpotentials/{id}/billing/override")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingAccess(principal, out var userId, Constants.Roles.Manager) is { } denied) return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, saveBillingOverrideValidator);
        if (error != null) return error;

        // Removing an override is always allowed; setting one needs the Admin switch.
        if (dto!.Enabled && !await BillingOverrideAllowedAsync())
            return new ConflictObjectResult("Billing override is turned off. A global Admin can allow it under App Settings, CRM.");

        // Taking the override off a Billable potential that is not ready would leave it Billable and not ready.
        if (!dto.Enabled)
        {
            var lockProblem = await BillableStaysReadyProblemAsync(id, null, null, ignoreOverride: true);
            if (lockProblem != null)
                return new ObjectResult(lockProblem) { StatusCode = 409 };
        }

        var (profile, problem) = await BillingProfileForEditAsync(id, userId);
        if (problem != null) return problem;

        profile!.ReadinessOverride = dto!.Enabled;
        profile.OverrideReason = dto.Enabled ? BlankToNull(dto.Reason) : null;
        profile.OverriddenByUserId = dto.Enabled ? userId : null;
        profile.OverriddenAt = dto.Enabled ? DateTimeOffset.UtcNow : null;
        profile.UpdatedAt = DateTimeOffset.UtcNow;
        profile.UpdatedByUserId = userId;
        await db.SaveChangesAsync();
        return new OkObjectResult(await LoadBillingAsync(id));
    }

    private async Task<bool> BillingOverrideAllowedAsync() =>
        CrmBillingOverrideRules.IsEnabled(await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.CrmBillingOverrideEnabled)
            .Select(s => s.Value)
            .FirstOrDefaultAsync());

    [Function("UploadCrmBillingDocument")]
    public async Task<IActionResult> UploadBillingDocumentAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmpotentials/{id}/billing/documents")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingAccess(principal, out var userId) is { } denied) return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, uploadBillingDocumentValidator);
        if (error != null) return error;

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(dto!.ContentBase64);
        }
        catch (FormatException)
        {
            return new BadRequestObjectResult("File content is not valid.");
        }

        var fileName = CrmAttachmentRules.SafeFileName(dto.FileName);
        if (!CrmAttachmentRules.TryValidate(fileName, bytes.Length, out var fileError))
            return new BadRequestObjectResult(fileError);

        var (profile, problem) = await BillingProfileForEditAsync(id, userId);
        if (problem != null) return problem;

        var access = await TryGetCrmDriveAsync();
        if (access.Error != null) return access.Error;

        var mime = string.IsNullOrWhiteSpace(dto.MimeType) ? "application/octet-stream" : TrimMime(dto.MimeType);
        string driveFileId;
        try
        {
            await using var stream = new MemoryStream(bytes);
            var uploaded = await drive.UploadFileAsync(access.Token!, stream, fileName, mime, access.FolderId);
            if (string.IsNullOrEmpty(uploaded.Id))
                return new ObjectResult("The file could not be saved to Drive.") { StatusCode = 409 };
            driveFileId = uploaded.Id;
        }
        catch (Exception)
        {
            return new ObjectResult("The file could not be saved to Drive.") { StatusCode = 409 };
        }

        db.BillingDocuments.Add(new BillingDocument
        {
            BillingDocumentId = Guid.NewGuid().ToString(),
            BillingProfileId = profile!.BillingProfileId,
            Kind = dto.Kind,
            IsSigned = dto.Kind == BillingReadinessRules.KindAgreement && dto.IsSigned,
            OriginalFileName = fileName,
            MimeType = mime,
            SizeBytes = bytes.Length,
            DriveFileId = driveFileId,
            UploadedAt = DateTimeOffset.UtcNow,
            UploadedByUserId = userId
        });
        try
        {
            await db.SaveChangesAsync();
        }
        catch
        {
            if (await TryDeleteDriveFileAsync(access.Token!, driveFileId) != null)
                logger.LogWarning("CRM Drive file {FileId} could not be removed after its billing document failed to save.", driveFileId);
            throw;
        }

        return new OkObjectResult(await LoadBillingAsync(id));
    }

    [Function("DownloadCrmBillingDocument")]
    public async Task<IActionResult> DownloadBillingDocumentAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmpotentials/{id}/billing/documents/{documentId}")] HttpRequestData req,
        string id,
        string documentId)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingRead(principal, out _) is { } denied) return denied;

        var document = await BillingDocumentAsync(id, documentId, track: false);
        if (document == null)
            return new NotFoundObjectResult("Document not found.");

        var access = await TryGetCrmDriveAsync();
        if (access.Error != null) return access.Error;

        try
        {
            var downloaded = await drive.DownloadFileContentAsync(access.Token!, document.DriveFileId);
            return new OkObjectResult(new CrmAttachmentContentDto
            {
                FileName = document.OriginalFileName,
                MimeType = string.IsNullOrWhiteSpace(downloaded.MimeType) ? document.MimeType : downloaded.MimeType,
                ContentBase64 = Convert.ToBase64String(downloaded.Content)
            });
        }
        catch (Google.GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return new NotFoundObjectResult("That file is no longer in Drive.");
        }
        catch (Exception)
        {
            return new ObjectResult("The file could not be downloaded.") { StatusCode = 409 };
        }
    }

    [Function("DeleteCrmBillingDocument")]
    public async Task<IActionResult> DeleteBillingDocumentAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "crmpotentials/{id}/billing/documents/{documentId}")] HttpRequestData req,
        string id,
        string documentId)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingAccess(principal, out _, Constants.Roles.Manager) is { } denied) return denied;

        var document = await BillingDocumentAsync(id, documentId, track: true);
        if (document == null)
            return new NotFoundObjectResult("Document not found.");

        var lockProblem = await BillableStaysReadyProblemAsync(id, null, documentId);
        if (lockProblem != null)
            return new ObjectResult(lockProblem) { StatusCode = 409 };

        string? driveToken = null;
        if (!string.IsNullOrEmpty(document.DriveFileId))
        {
            var access = await TryGetCrmDriveAsync();
            if (access.Error != null) return access.Error;
            driveToken = access.Token;
        }

        // Row first, then the file: a Drive failure can only leave an unreferenced file behind.
        var driveFileId = document.DriveFileId;
        db.BillingDocuments.Remove(document);
        await db.SaveChangesAsync();
        if (driveToken != null)
            await RemoveDriveFilesAfterDeleteAsync(driveToken, [driveFileId]);
        return new OkObjectResult(await LoadBillingAsync(id));
    }

    [Function("SaveCrmBillingSchedule")]
    public async Task<IActionResult> SaveBillingScheduleAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmpotentials/{id}/billing/schedule")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingAccess(principal, out var userId) is { } denied) return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, saveBillingScheduleValidator);
        if (error != null) return error;

        var current = await LoadBillingAsync(id);
        if (current == null)
            return new NotFoundObjectResult("Potential not found.");
        if (!current.IsReady)
        {
            var notReady = BillingReadinessRules.NotReadyMessage(
                current.Conditions.Select(c => new BillingCondition(c.Key, c.Label, c.Met)));
            return new ObjectResult("The billing schedule unlocks once billing is ready. " + notReady) { StatusCode = 409 };
        }

        var (profile, problem) = await BillingProfileForEditAsync(id, userId);
        if (problem != null) return problem;

        await db.Entry(profile!).Collection(p => p.ScheduleItems).LoadAsync();
        db.BillingScheduleItems.RemoveRange(profile!.ScheduleItems);
        var order = 0;
        foreach (var item in dto!.Items)
        {
            db.BillingScheduleItems.Add(new BillingScheduleItem
            {
                BillingScheduleItemId = Guid.NewGuid().ToString(),
                BillingProfileId = profile.BillingProfileId,
                ExpectedDate = item.ExpectedDate.Date,
                ExpectedAmount = item.ExpectedAmount,
                Milestone = BlankToNull(item.Milestone),
                SortOrder = order++
            });
        }

        profile.UpdatedAt = DateTimeOffset.UtcNow;
        profile.UpdatedByUserId = userId;
        await db.SaveChangesAsync();
        return new OkObjectResult(await LoadBillingAsync(id));
    }

    [Function("GetCrmBillingReadiness")]
    public async Task<IActionResult> GetBillingReadinessAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmbillingreadiness")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingRead(principal, out _) is { } denied) return denied;

        var ids = CrmListFilter.Split(req.Query["potentialIds"]) ?? [];
        if (ids.Count > CrmListFilter.MaxReadinessIds)
            return new BadRequestObjectResult($"Ask about at most {CrmListFilter.MaxReadinessIds} potentials at a time.");

        // One query for every id, then the same readiness rule per profile.
        var profiles = await db.BillingProfiles.AsNoTracking()
            .Where(p => ids.Contains(p.PotentialId))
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

        var result = ids.Select(id =>
        {
            profiles.TryGetValue(id, out var profile);
            var conditions = BillingReadinessRules.Evaluate(
                profile?.PoNumber, profile?.InvoicingMethod, profile?.BillableContactName, profile?.BillableContactEmail,
                profile?.HasAgreement ?? false, profile?.HasPo ?? false).ToList();
            return new BillingReadinessDto
            {
                PotentialId = id,
                IsReady = BillingReadinessRules.IsReady(conditions) || (profile?.ReadinessOverride ?? false)
            };
        }).ToList();

        return new OkObjectResult(result);
    }

    [Function("GetCrmInvoicingMethods")]
    public async Task<IActionResult> GetInvoicingMethodsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crminvoicingmethods")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireBillingRead(principal, out _) is { } denied) return denied;
        return new OkObjectResult(await InvoicingMethodsAsync());
    }

    [Function("SaveCrmInvoicingMethods")]
    public Task<IActionResult> SaveInvoicingMethodsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crminvoicingmethods")] HttpRequestData req) =>
        SavePickListAsync(
            req,
            Constants.SettingKeys.CrmInvoicingMethods,
            "invoicing method",
            db.BillingProfiles.AsNoTracking().Select(p => p.InvoicingMethod),
            "JSON array of ways a CRM potential can be invoiced.");

    private async Task<IReadOnlyList<string>> InvoicingMethodsAsync() =>
        await PickListAsync(Constants.SettingKeys.CrmInvoicingMethods, CrmPickListRules.DefaultInvoicingMethods);

    private async Task<BillingDocument?> BillingDocumentAsync(string potentialId, string documentId, bool track)
    {
        var query = track ? db.BillingDocuments : db.BillingDocuments.AsNoTracking();
        return await (
            from document in query
            join profile in db.BillingProfiles.AsNoTracking() on document.BillingProfileId equals profile.BillingProfileId
            where profile.PotentialId == potentialId && document.BillingDocumentId == documentId
            select document).FirstOrDefaultAsync();
    }

    /// <summary>The profile for editing: created on first save. Billing opens once the potential is won.</summary>
    private async Task<(BillingProfile? Profile, IActionResult? Error)> BillingProfileForEditAsync(string potentialId, string userId)
    {
        var outcome = await db.Potentials.AsNoTracking()
            .Where(p => p.PotentialId == potentialId)
            .Select(p => new { p.IsArchived, Outcome = p.Stage!.Outcome })
            .FirstOrDefaultAsync();
        if (outcome == null)
            return (null, new NotFoundObjectResult("Potential not found."));
        if (outcome.IsArchived)
            return (null, new BadRequestObjectResult("An archived potential can't be changed. Restore it first."));
        if (!CrmStageRules.IsWonLike(outcome.Outcome))
            return (null, new ObjectResult("Billing opens once the potential is Closed Won.") { StatusCode = 409 });

        var profile = await db.BillingProfiles.FirstOrDefaultAsync(p => p.PotentialId == potentialId);
        if (profile != null)
            return (profile, null);

        var now = DateTimeOffset.UtcNow;
        profile = new BillingProfile
        {
            BillingProfileId = Guid.NewGuid().ToString(),
            PotentialId = potentialId,
            CreatedAt = now,
            UpdatedAt = now,
            UpdatedByUserId = userId
        };
        db.BillingProfiles.Add(profile);
        return (profile, null);
    }

    private Task<string?> BillableStaysReadyProblemAsync(
        string potentialId,
        (string? PoNumber, string? InvoicingMethod, string? ContactName, string? ContactEmail)? newDetails,
        string? excludeDocumentId,
        bool ignoreOverride = false) =>
        BillingLock.ProblemAsync(db, potentialId, newDetails, excludeDocumentId, ignoreOverride);

    private Task<bool> IsBillingOverriddenAsync(string potentialId) =>
        db.BillingProfiles.AsNoTracking().AnyAsync(p => p.PotentialId == potentialId && p.ReadinessOverride);

    private async Task<List<BillingCondition>> BillingConditionsAsync(string potentialId)
    {
        var profile = await db.BillingProfiles.AsNoTracking()
            .Where(p => p.PotentialId == potentialId)
            .Select(p => new
            {
                p.PoNumber,
                p.InvoicingMethod,
                p.BillableContactName,
                p.BillableContactEmail,
                HasAgreement = p.Documents.Any(d => d.Kind == BillingReadinessRules.KindAgreement),
                HasPo = p.Documents.Any(d => d.Kind == BillingReadinessRules.KindPurchaseOrder)
            })
            .FirstOrDefaultAsync();
        return BillingReadinessRules.Evaluate(
            profile?.PoNumber, profile?.InvoicingMethod, profile?.BillableContactName, profile?.BillableContactEmail,
            profile?.HasAgreement ?? false, profile?.HasPo ?? false).ToList();
    }

    private async Task<BillingDto?> LoadBillingAsync(string potentialId)
    {
        var potential = await db.Potentials.AsNoTracking()
            .Where(p => p.PotentialId == potentialId)
            .Select(p => new { p.Amount })
            .FirstOrDefaultAsync();
        if (potential == null)
            return null;

        var profile = await db.BillingProfiles.AsNoTracking()
            .Include(p => p.Documents)
            .Include(p => p.ScheduleItems)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.PotentialId == potentialId);
        var conditions = await BillingConditionsAsync(potentialId);

        var uploaderNames = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var uploaderId in (profile?.Documents ?? []).Select(d => d.UploadedByUserId).Distinct())
            uploaderNames[uploaderId] = await AuthorNameAsync(uploaderId);

        return new BillingDto
        {
            PotentialId = potentialId,
            PoNumber = profile?.PoNumber,
            InvoicingMethod = profile?.InvoicingMethod,
            BillableContactName = profile?.BillableContactName,
            BillableContactEmail = profile?.BillableContactEmail,
            BillableContactPhone = profile?.BillableContactPhone,
            HasRecord = profile != null,
            DealAmount = potential.Amount,
            Documents = (profile?.Documents ?? [])
                .OrderBy(d => d.UploadedAt)
                .Select(d => new BillingDocumentDto
                {
                    BillingDocumentId = d.BillingDocumentId,
                    Kind = d.Kind,
                    IsSigned = d.IsSigned,
                    OriginalFileName = d.OriginalFileName,
                    MimeType = d.MimeType,
                    SizeBytes = d.SizeBytes,
                    UploadedAt = d.UploadedAt,
                    UploadedByName = uploaderNames.GetValueOrDefault(d.UploadedByUserId)
                }).ToList(),
            Schedule = (profile?.ScheduleItems ?? [])
                .OrderBy(i => i.SortOrder)
                .Select(i => new BillingScheduleItemDto
                {
                    BillingScheduleItemId = i.BillingScheduleItemId,
                    ExpectedDate = i.ExpectedDate,
                    ExpectedAmount = i.ExpectedAmount,
                    Milestone = i.Milestone
                }).ToList(),
            Conditions = conditions.Select(c => new BillingConditionDto { Key = c.Key, Label = c.Label, Met = c.Met }).ToList(),
            IsReady = BillingReadinessRules.IsReady(conditions) || (profile?.ReadinessOverride ?? false),
            IsOverridden = profile?.ReadinessOverride ?? false,
            OverrideAllowed = await BillingOverrideAllowedAsync(),
            OverrideReason = profile?.ReadinessOverride == true ? profile.OverrideReason : null,
            OverriddenByName = profile?.ReadinessOverride == true && profile.OverriddenByUserId != null
                ? await AuthorNameAsync(profile.OverriddenByUserId) : null,
            OverriddenAt = profile?.ReadinessOverride == true ? profile.OverriddenAt : null
        };
    }

    /// <summary>
    /// Why a potential cannot move into this stage because of billing, or null. Only a Billable stage
    /// needs the potential to be ready.
    /// </summary>
    private async Task<string?> BillingMoveProblemAsync(string potentialId, CrmStage stage)
    {
        if (!string.Equals(stage.Outcome, CrmStageRules.Billable, StringComparison.Ordinal))
            return null;
        if (await IsBillingOverriddenAsync(potentialId))
            return null;
        return BillingReadinessRules.NotReadyMessage(await BillingConditionsAsync(potentialId));
    }
}
