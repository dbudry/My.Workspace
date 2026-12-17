using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Shared.Constants;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;

namespace My.Functions;

public partial class CrmFunctions
{
    [Function("CreateCrmPotentialStatus")]
    public async Task<IActionResult> CreateStatusAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmpotentials/{id}/statuses")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out var userId, Constants.Roles.Editor) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, createStatusValidator);
        if (error != null) return error;

        var potential = await db.Potentials.AsNoTracking().AnyAsync(row => row.PotentialId == id);
        if (!potential)
            return new NotFoundObjectResult("Potential not found.");

        var stage = await db.CrmStages.AsNoTracking()
            .Where(row => row.CrmStageId == dto!.CrmStageId)
            .Select(row => new { row.CrmStageId, row.Name })
            .FirstOrDefaultAsync();
        if (stage == null)
            return new BadRequestObjectResult("Stage not found.");

        var status = new PotentialStatus
        {
            PotentialStatusId = Guid.NewGuid().ToString(),
            PotentialId = id,
            CrmStageId = stage.CrmStageId,
            StatusDate = dto!.StatusDate.Date,
            Body = dto.Body.Trim(),
            CreatedByUserId = userId,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.PotentialStatuses.Add(status);
        await db.SaveChangesAsync();

        var author = await AuthorNameAsync(userId);
        return new OkObjectResult(new PotentialStatusDto
        {
            PotentialStatusId = status.PotentialStatusId,
            PotentialId = status.PotentialId,
            CrmStageId = status.CrmStageId,
            StageName = stage.Name,
            StatusDate = status.StatusDate,
            Body = status.Body,
            CreatedAt = status.CreatedAt,
            CreatedByName = author
        });
    }

    [Function("CreateCrmDiscussion")]
    public async Task<IActionResult> CreateDiscussionAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "crmpotentials/{id}/discussions")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireScopedCrm(principal, out var userId, Constants.Roles.User) is { } denied)
            return denied;

        var (dto, error) = await RequestValidator.ReadJsonAndValidateAsync(req, createDiscussionValidator);
        if (error != null) return error;

        var potential = await db.Potentials.AsNoTracking()
            .Where(row => row.PotentialId == id)
            .Select(row => new { row.PotentialId, row.Name, row.CrmStageId })
            .FirstOrDefaultAsync();
        if (potential == null)
            return new NotFoundObjectResult("Potential not found.");

        string? parentId = null;
        if (!string.IsNullOrWhiteSpace(dto!.ParentCrmDiscussionId))
        {
            var parent = await db.CrmDiscussions.AsNoTracking()
                .Where(row => row.CrmDiscussionId == dto.ParentCrmDiscussionId)
                .Select(row => new { row.PotentialId, row.ParentCrmDiscussionId })
                .FirstOrDefaultAsync();
            if (parent == null || parent.PotentialId != potential.PotentialId)
                return new BadRequestObjectResult("The comment being replied to was not found on this potential.");
            if (!CrmDiscussionThreadRules.CanReplyTo(parent.ParentCrmDiscussionId))
                return new BadRequestObjectResult("Replies can only be made to a top-level comment, not to another reply.");
            parentId = dto.ParentCrmDiscussionId;
        }

        var stageName = await db.CrmStages.AsNoTracking()
            .Where(row => row.CrmStageId == potential.CrmStageId)
            .Select(row => row.Name)
            .FirstOrDefaultAsync() ?? "";

        // Only people the comment actually names with "@Name" are tagged, so a caller cannot e-mail
        // arbitrary CRM users by listing ids the text never mentions.
        var message = dto.Message.Trim();
        var candidates = await CrmUsersQuery()
            .Where(user => dto.MentionedUserIds.Contains(user.Id) && user.Id != userId)
            .Select(user => new { user.Id, user.FirstName, user.LastName, user.Email })
            .ToListAsync();
        var mentionedIds = candidates
            .Where(user => message.Contains("@" + UserDisplayNameRules.Resolve(user.FirstName, user.LastName, user.Email), StringComparison.OrdinalIgnoreCase))
            .Select(user => user.Id)
            .Distinct()
            .ToList();

        var note = new CrmDiscussion
        {
            CrmDiscussionId = Guid.NewGuid().ToString(),
            PotentialId = potential.PotentialId,
            CrmStageId = potential.CrmStageId,
            AuthorUserId = userId,
            Message = message,
            ParentCrmDiscussionId = parentId,
            NeedsAttention = dto.NeedsAttention,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.CrmDiscussions.Add(note);
        foreach (var mentionedId in mentionedIds)
            db.CrmDiscussionMentions.Add(new CrmDiscussionMention { CrmDiscussionId = note.CrmDiscussionId, UserId = mentionedId });
        await db.SaveChangesAsync();

        var author = await AuthorNameAsync(userId);
        var followWarning = await NotifyFollowersAsync(userId, potential.PotentialId, potential.Name, stageName, author, note.Message);
        var mentionWarning = await NotifyMentionedAsync(mentionedIds, potential.Name, stageName, author, note.Message);
        return new OkObjectResult(new CrmDiscussionDto
        {
            CrmDiscussionId = note.CrmDiscussionId,
            PotentialId = note.PotentialId,
            CrmStageId = note.CrmStageId,
            StageName = stageName,
            Message = note.Message,
            CreatedAt = note.CreatedAt,
            ParentCrmDiscussionId = note.ParentCrmDiscussionId,
            NeedsAttention = note.NeedsAttention,
            AuthorName = author,
            EmailWarning = followWarning ?? mentionWarning
        });
    }

    /// <summary>Emails every explicitly tagged user immediately, regardless of follow state or
    /// CrmNotifyOnFollowedActivity — being tagged is a separate, always-on channel.</summary>
    private async Task<string?> NotifyMentionedAsync(
        List<string> mentionedUserIds, string potentialName, string stageName, string? authorName, string message)
    {
        if (mentionedUserIds.Count == 0)
            return null;

        var addresses = await db.Users.AsNoTracking()
            .Where(user => mentionedUserIds.Contains(user.Id) && user.Email != null && user.Email != "")
            .Select(user => user.Email!)
            .Distinct()
            .ToListAsync();
        if (addresses.Count == 0)
            return null;

        var who = string.IsNullOrWhiteSpace(authorName) ? "Someone" : authorName;
        return await mailer.SendAsync(
            addresses,
            $"CRM: {potentialName} — you were tagged",
            $"{who} tagged you on {stageName}:{Environment.NewLine}{Environment.NewLine}{message}");
    }

    /// <summary>Emails every CRM-scoped user who effectively follows this potential and has not opted out, except the author.</summary>
    private async Task<string?> NotifyFollowersAsync(
        string authorUserId,
        string potentialId,
        string potentialName,
        string stageName,
        string? authorName,
        string message)
    {
        var addresses = await FollowerEmailsAsync(potentialId, authorUserId);
        if (addresses.Count == 0)
            return null;

        var who = string.IsNullOrWhiteSpace(authorName) ? "Someone" : authorName;
        return await mailer.SendAsync(
            addresses,
            $"CRM: {potentialName}",
            $"{who} on {stageName}:{Environment.NewLine}{Environment.NewLine}{message}");
    }

    /// <summary>
    /// Email addresses of CRM-scoped users who effectively follow this potential and have not
    /// opted out of follow notifications, excluding the given user ids (e.g. the author/editor,
    /// the owner — who gets notified through their own separate channel instead).
    /// </summary>
    private async Task<List<string>> FollowerEmailsAsync(string potentialId, params string[] excludeUserIds)
    {
        // EF Core's "one SQL parameter per item" translation (configured in Program.cs) requires
        // an IList, not a HashSet, for a Contains(...) collection.
        var excluded = excludeUserIds.Distinct(StringComparer.Ordinal).ToList();
        var (systemDefault, _) = await FollowDefaultsAsync(excludeUserIds.Length > 0 ? excludeUserIds[0] : "");
        var overrides = await db.CrmFollows.AsNoTracking()
            .Where(f => f.PotentialId == potentialId)
            .ToDictionaryAsync(f => f.UserId, f => f.IsFollowing);

        var candidates = await (
            from user in CrmUsersQuery()
            join settings in db.UserSettings.AsNoTracking() on user.Id equals settings.UserId into settingsJoin
            from settings in settingsJoin.DefaultIfEmpty()
            where !excluded.Contains(user.Id) && user.Email != null && user.Email != ""
            select new
            {
                user.Id,
                Email = user.Email!,
                PersonalDefault = settings != null ? (bool?)settings.CrmFollowPersonalDefault : null,
                NotifyOnFollowedActivity = settings == null || settings.CrmNotifyOnFollowedActivity
            }).ToListAsync();

        return candidates
            .Where(c => c.NotifyOnFollowedActivity
                && CrmFollowRules.EffectiveFollow(systemDefault, c.PersonalDefault, overrides.TryGetValue(c.Id, out var o) ? o : null))
            .Select(c => c.Email)
            .Distinct()
            .ToList();
    }

    [Function("MarkCrmMentionsViewed")]
    public async Task<IActionResult> MarkMentionsViewedAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "crmpotentials/{id}/discussions/mentions/viewed")] HttpRequestData req,
        string id)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out var userId) is { } denied) return denied;

        var unviewed = await db.CrmDiscussionMentions
            .Where(mention => mention.UserId == userId && mention.ViewedAt == null
                && db.CrmDiscussions.Any(note => note.CrmDiscussionId == mention.CrmDiscussionId && note.PotentialId == id))
            .ToListAsync();
        if (unviewed.Count == 0)
            return new NoContentResult();

        var now = DateTimeOffset.UtcNow;
        foreach (var mention in unviewed)
            mention.ViewedAt = now;
        await db.SaveChangesAsync();
        return new NoContentResult();
    }

    private async Task<string?> AuthorNameAsync(string userId)
    {
        var user = await db.Users.AsNoTracking()
            .Where(row => row.Id == userId)
            .Select(row => new { row.FirstName, row.LastName, row.Email })
            .FirstOrDefaultAsync();
        return user == null ? null : UserDisplayNameRules.Resolve(user.FirstName, user.LastName, user.Email);
    }
}
