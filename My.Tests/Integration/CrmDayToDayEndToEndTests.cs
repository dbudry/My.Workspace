using Microsoft.EntityFrameworkCore;
using My.DAL.Data;
using My.DAL.Models;
using My.Shared.Constants;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using My.Shared.Rules;
using Xunit;
using static My.Tests.Integration.EndpointHarness;

namespace My.Tests.Integration;

/// <summary>
/// Walks the "day to day" CRM workflow from the in-app Help (Help → CRM) through the real endpoint code
/// and a real SQL Server: create, next action, move between stages, close won/lost, bulk update, follow,
/// discussion and tagging. Each test builds its own users, account and potentials and removes them.
/// Settings that are global (pick lists, switches) are restored in a finally block, and every test in this
/// class runs serially because they share those settings.
/// </summary>
[Collection(CrmEndToEndCollection.Name)]
public class CrmDayToDayEndToEndTests
{
    [SqlServerFact]
    public async Task Editor_creates_a_potential_and_becomes_its_owner_while_a_reader_is_refused()
    {
        await using var world = await CrmWorld.CreateAsync();

        var created = await world.CreatePotentialAsync(world.Editor, "Owner check");
        Assert.Equal(world.Editor.Id, created.OwnerUserId);
        Assert.Equal(world.Lead.CrmStageId, created.CrmStageId);

        var reader = await world.Harness.CrmAsync("CreateCrmPotential", world.Reader, "POST", "/api/crmpotentials",
            new CreatePotentialDto { Name = "Nope", CrmStageId = world.Lead.CrmStageId });
        Assert.Equal(403, reader.Status);

        var anonymous = await world.Harness.CrmAsync("CreateCrmPotential", null, "POST", "/api/crmpotentials",
            new CreatePotentialDto { Name = "Nope", CrmStageId = world.Lead.CrmStageId });
        Assert.Equal(401, anonymous.Status);
    }

    [SqlServerFact]
    public async Task A_past_due_next_action_shows_under_Overdue_and_clearing_it_removes_it()
    {
        await using var world = await CrmWorld.CreateAsync();
        var overdue = await world.CreatePotentialAsync(world.Editor, "Overdue deal");
        var future = await world.CreatePotentialAsync(world.Editor, "Future deal");
        var today = DateTime.Today;

        var set = await world.Harness.CrmAsync("SetCrmPotentialNextAction", world.Editor, "POST",
            $"/api/crmpotentials/{overdue.PotentialId}/next-action",
            new SetNextActionDto { NextAction = "Call to confirm budget", NextActionDue = today.AddDays(-2) }, overdue.PotentialId);
        Assert.Equal(200, set.Status);
        await world.Harness.CrmAsync("SetCrmPotentialNextAction", world.Editor, "POST",
            $"/api/crmpotentials/{future.PotentialId}/next-action",
            new SetNextActionDto { NextAction = "Send quote", NextActionDue = today.AddDays(5) }, future.PotentialId);

        var overdueList = await world.ListAsync(world.Editor, $"overdue=true&today={today:yyyy-MM-dd}&mine=true");
        Assert.Contains(overdueList, item => item.PotentialId == overdue.PotentialId);
        Assert.DoesNotContain(overdueList, item => item.PotentialId == future.PotentialId);

        // Both fields blank clears it, and it leaves the overdue list.
        var cleared = await world.Harness.CrmAsync("SetCrmPotentialNextAction", world.Editor, "POST",
            $"/api/crmpotentials/{overdue.PotentialId}/next-action",
            new SetNextActionDto { NextAction = "", NextActionDue = null }, overdue.PotentialId);
        Assert.Null(cleared.As<PotentialDetailDto>().NextAction);
        Assert.Null(cleared.As<PotentialDetailDto>().NextActionDue);
        var after = await world.ListAsync(world.Editor, $"overdue=true&today={today:yyyy-MM-dd}&mine=true");
        Assert.DoesNotContain(after, item => item.PotentialId == overdue.PotentialId);
    }

    [SqlServerFact]
    public async Task Moving_a_card_updates_probability_records_history_and_won_or_lost_close_it()
    {
        await using var world = await CrmWorld.CreateAsync();
        var potential = await world.CreatePotentialAsync(world.Editor, "Moves forward");

        // Lead -> Proposal: probability follows the stage default, and the move is in the history.
        var toProposal = await world.MoveAsync(world.Editor, potential.PotentialId, world.Proposal.CrmStageId);
        Assert.Equal(200, toProposal.Status);
        var detail = toProposal.As<PotentialDetailDto>();
        Assert.Equal(world.Proposal.DefaultProbability, detail.Probability);
        Assert.Null(detail.ActualCloseDate);
        var move = Assert.Single(detail.StageChanges);
        Assert.Equal("Lead", move.FromStageName);
        Assert.Equal("Proposal", move.ToStageName);
        Assert.Equal(world.Editor.Name, move.ChangedByName);

        // Closed Won fills Actual Close with today.
        var won = (await world.MoveAsync(world.Editor, potential.PotentialId, world.ClosedWon.CrmStageId)).As<PotentialDetailDto>();
        Assert.Equal(DateTime.UtcNow.Date, won.ActualCloseDate!.Value.Date);
        Assert.Equal(100, won.Probability);

        // Reopening clears the Actual Close date again.
        var reopened = (await world.MoveAsync(world.Editor, potential.PotentialId, world.Proposal.CrmStageId)).As<PotentialDetailDto>();
        Assert.Null(reopened.ActualCloseDate);

        // Closed Lost needs a reason from the list, and the reason is cleared on reopening.
        var noReason = await world.MoveAsync(world.Editor, potential.PotentialId, world.ClosedLost.CrmStageId);
        Assert.Equal(400, noReason.Status);
        var badReason = await world.MoveAsync(world.Editor, potential.PotentialId, world.ClosedLost.CrmStageId, "Not a listed reason");
        Assert.Equal(400, badReason.Status);
        var lost = (await world.MoveAsync(world.Editor, potential.PotentialId, world.ClosedLost.CrmStageId, "Price")).As<PotentialDetailDto>();
        Assert.Equal("Price", lost.LostReason);
        Assert.Equal(0, lost.Probability);
        var backOpen = (await world.MoveAsync(world.Editor, potential.PotentialId, world.Lead.CrmStageId)).As<PotentialDetailDto>();
        Assert.Null(backOpen.LostReason);
        Assert.Equal(5, backOpen.StageChanges.Count);
    }

    [SqlServerFact]
    public async Task Only_an_editor_can_move_a_potential_and_an_archived_one_cannot_be_moved()
    {
        await using var world = await CrmWorld.CreateAsync();
        var potential = await world.CreatePotentialAsync(world.Editor, "Role gate");

        Assert.Equal(403, (await world.MoveAsync(world.Reader, potential.PotentialId, world.Proposal.CrmStageId)).Status);
        Assert.Equal(403, (await world.MoveAsync(world.Analyst, potential.PotentialId, world.Proposal.CrmStageId)).Status);
        Assert.Equal(401, (await world.MoveAsync(null, potential.PotentialId, world.Proposal.CrmStageId)).Status);

        var archive = await world.Harness.CrmAsync("ArchiveCrmPotential", world.Manager, "POST",
            $"/api/crmpotentials/{potential.PotentialId}/archive", new SetPotentialArchivedDto { IsArchived = true }, potential.PotentialId);
        Assert.Equal(200, archive.Status);
        Assert.Equal(400, (await world.MoveAsync(world.Editor, potential.PotentialId, world.Proposal.CrmStageId)).Status);
        var editorArchive = await world.Harness.CrmAsync("ArchiveCrmPotential", world.Editor, "POST",
            $"/api/crmpotentials/{potential.PotentialId}/archive", new SetPotentialArchivedDto { IsArchived = false }, potential.PotentialId);
        Assert.Equal(403, editorArchive.Status);
    }

    [SqlServerFact]
    public async Task Bulk_update_moves_several_and_only_a_manager_can_change_the_owner()
    {
        await using var world = await CrmWorld.CreateAsync();
        var first = await world.CreatePotentialAsync(world.Editor, "Bulk one");
        var second = await world.CreatePotentialAsync(world.Editor, "Bulk two");
        var archived = await world.CreatePotentialAsync(world.Editor, "Bulk archived");
        await world.Harness.CrmAsync("ArchiveCrmPotential", world.Manager, "POST",
            $"/api/crmpotentials/{archived.PotentialId}/archive", new SetPotentialArchivedDto { IsArchived = true }, archived.PotentialId);
        var ids = new List<string> { first.PotentialId, second.PotentialId, archived.PotentialId };

        var moved = await world.Harness.CrmAsync("BulkUpdateCrmPotentials", world.Editor, "POST", "/api/crmpotentialsbulk",
            new BulkUpdatePotentialsDto { PotentialIds = ids, CrmStageId = world.Proposal.CrmStageId });
        var result = moved.As<BulkPotentialsResultDto>();
        Assert.Equal(2, result.Updated);
        Assert.Equal(1, result.Skipped);

        // Moving again is a no-op and counted as skipped.
        var again = (await world.Harness.CrmAsync("BulkUpdateCrmPotentials", world.Editor, "POST", "/api/crmpotentialsbulk",
            new BulkUpdatePotentialsDto { PotentialIds = ids, CrmStageId = world.Proposal.CrmStageId })).As<BulkPotentialsResultDto>();
        Assert.Equal(0, again.Updated);

        var editorOwner = await world.Harness.CrmAsync("BulkUpdateCrmPotentials", world.Editor, "POST", "/api/crmpotentialsbulk",
            new BulkUpdatePotentialsDto { PotentialIds = ids, OwnerUserId = world.Manager.Id });
        Assert.Equal(403, editorOwner.Status);

        var managerOwner = (await world.Harness.CrmAsync("BulkUpdateCrmPotentials", world.Manager, "POST", "/api/crmpotentialsbulk",
            new BulkUpdatePotentialsDto { PotentialIds = ids, OwnerUserId = world.Manager.Id })).As<BulkPotentialsResultDto>();
        Assert.Equal(2, managerOwner.Updated);

        // A move into Closed Lost asks for one reason that applies to all of them.
        var lostNoReason = await world.Harness.CrmAsync("BulkUpdateCrmPotentials", world.Editor, "POST", "/api/crmpotentialsbulk",
            new BulkUpdatePotentialsDto { PotentialIds = ids, CrmStageId = world.ClosedLost.CrmStageId });
        Assert.Equal(400, lostNoReason.Status);
        var lost = (await world.Harness.CrmAsync("BulkUpdateCrmPotentials", world.Editor, "POST", "/api/crmpotentialsbulk",
            new BulkUpdatePotentialsDto { PotentialIds = ids, CrmStageId = world.ClosedLost.CrmStageId, LostReason = "Timing" })).As<BulkPotentialsResultDto>();
        Assert.Equal(2, lost.Updated);
        await using var db = world.Harness.NewDb();
        Assert.All(await db.Potentials.Where(p => ids.Contains(p.PotentialId) && !p.IsArchived).ToListAsync(),
            p => Assert.Equal("Timing", p.LostReason));
    }

    [SqlServerFact]
    public async Task Following_puts_a_potential_on_the_followed_list_and_the_dashboard_tile()
    {
        await using var world = await CrmWorld.CreateAsync();
        var potential = await world.CreatePotentialAsync(world.Editor, "Follow me");

        Assert.False((await world.GetAsync(world.Reader, potential.PotentialId)).IsFollowing);
        var follow = await world.Harness.CrmAsync("SetCrmFollow", world.Reader, "PUT",
            $"/api/crmpotentials/{potential.PotentialId}/follow", new SetCrmFollowDto { IsFollowing = true }, potential.PotentialId);
        Assert.Equal(200, follow.Status);
        Assert.True((await world.GetAsync(world.Reader, potential.PotentialId)).IsFollowing);

        var followed = await world.ListAsync(world.Reader, "following=true");
        Assert.Contains(followed, item => item.PotentialId == potential.PotentialId);
        var tile = (await world.Harness.CrmAsync("GetCrmFollowing", world.Reader, "GET", "/api/crmfollowing")).As<List<PotentialListItemDto>>();
        Assert.Contains(tile, item => item.PotentialId == potential.PotentialId);

        // Someone who did not follow it does not see it there.
        var other = (await world.Harness.CrmAsync("GetCrmFollowing", world.Manager, "GET", "/api/crmfollowing")).As<List<PotentialListItemDto>>();
        Assert.DoesNotContain(other, item => item.PotentialId == potential.PotentialId);

        // Unfollowing removes the stored choice when it matches the default.
        await world.Harness.CrmAsync("SetCrmFollow", world.Reader, "PUT",
            $"/api/crmpotentials/{potential.PotentialId}/follow", new SetCrmFollowDto { IsFollowing = false }, potential.PotentialId);
        Assert.False((await world.GetAsync(world.Reader, potential.PotentialId)).IsFollowing);
        await using var db = world.Harness.NewDb();
        Assert.False(await db.CrmFollows.AnyAsync(f => f.PotentialId == potential.PotentialId && f.UserId == world.Reader.Id));
    }

    [SqlServerFact]
    public async Task Discussion_replies_go_one_level_deep_and_tagging_records_who_was_tagged()
    {
        await using var world = await CrmWorld.CreateAsync();
        var potential = await world.CreatePotentialAsync(world.Editor, "Talk about it");
        var outsider = await world.Harness.CreateUserAsync("No Crm Role");

        var top = (await world.PostAsync(world.Reader, potential.PotentialId,
            new CreateCrmDiscussionDto { Message = "Waiting on their VP", NeedsAttention = true })).As<CrmDiscussionDto>();
        Assert.True(top.NeedsAttention);

        var reply = (await world.PostAsync(world.Editor, potential.PotentialId,
            new CreateCrmDiscussionDto { Message = "Thanks", ParentCrmDiscussionId = top.CrmDiscussionId })).As<CrmDiscussionDto>();
        Assert.Equal(top.CrmDiscussionId, reply.ParentCrmDiscussionId);

        var replyToReply = await world.PostAsync(world.Editor, potential.PotentialId,
            new CreateCrmDiscussionDto { Message = "Too deep", ParentCrmDiscussionId = reply.CrmDiscussionId });
        Assert.Equal(400, replyToReply.Status);

        // A parent from another potential is refused.
        var elsewhere = await world.CreatePotentialAsync(world.Editor, "Elsewhere");
        var wrongParent = await world.PostAsync(world.Editor, elsewhere.PotentialId,
            new CreateCrmDiscussionDto { Message = "Wrong place", ParentCrmDiscussionId = top.CrmDiscussionId });
        Assert.Equal(400, wrongParent.Status);

        // Tagging: only people with a CRM role are recorded, and never the author.
        await world.PostAsync(world.Editor, potential.PotentialId, new CreateCrmDiscussionDto
        {
            Message = "@Mandy Manager please look",
            MentionedUserIds = [world.Manager.Id, outsider.Id, world.Editor.Id]
        });
        await using (var db = world.Harness.NewDb())
        {
            var mentions = await db.CrmDiscussionMentions
                .Where(m => db.CrmDiscussions.Any(d => d.CrmDiscussionId == m.CrmDiscussionId && d.PotentialId == potential.PotentialId))
                .ToListAsync();
            var mention = Assert.Single(mentions);
            Assert.Equal(world.Manager.Id, mention.UserId);
            Assert.Null(mention.ViewedAt);
        }

        // Listing an id without naming the person in the text does not tag them.
        await world.PostAsync(world.Editor, potential.PotentialId, new CreateCrmDiscussionDto
        {
            Message = "No name in this comment",
            MentionedUserIds = [world.Reader.Id]
        });
        await using (var db = world.Harness.NewDb())
            Assert.DoesNotContain(await db.CrmDiscussionMentions.ToListAsync(), m => m.UserId == world.Reader.Id);

        // Opening the potential marks the tagged person's mentions as viewed.
        var viewed = await world.Harness.CrmAsync("MarkCrmMentionsViewed", world.Manager, "PUT",
            $"/api/crmpotentials/{potential.PotentialId}/discussions/mentions/viewed", null, potential.PotentialId);
        Assert.Equal(204, viewed.Status);
        await using (var db = world.Harness.NewDb())
            Assert.NotNull((await db.CrmDiscussionMentions.SingleAsync(m => m.UserId == world.Manager.Id)).ViewedAt);

        // A reader (User:Crm) may post. Someone with no CRM role may not.
        Assert.Equal(200, (await world.PostAsync(world.Reader, potential.PotentialId, new CreateCrmDiscussionDto { Message = "Reader post" })).Status);
        Assert.Equal(403, (await world.PostAsync(outsider, potential.PotentialId, new CreateCrmDiscussionDto { Message = "No access" })).Status);
    }

    [SqlServerFact]
    public async Task Stale_only_lists_an_open_potential_with_no_recent_activity()
    {
        await using var world = await CrmWorld.CreateAsync();
        var quiet = await world.CreatePotentialAsync(world.Editor, "Gone quiet");
        var busy = await world.CreatePotentialAsync(world.Editor, "Still active");

        // Make "Gone quiet" look 30 days old (no edit, status, post or attachment since).
        await using (var db = world.Harness.NewDb())
        {
            var old = DateTimeOffset.UtcNow.AddDays(-30);
            await db.Potentials.Where(p => p.PotentialId == quiet.PotentialId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.CreatedAt, old).SetProperty(p => p.UpdatedAt, old));
        }

        var stale = await world.ListAsync(world.Editor, "stale=true&mine=true");
        Assert.Contains(stale, item => item.PotentialId == quiet.PotentialId);
        Assert.DoesNotContain(stale, item => item.PotentialId == busy.PotentialId);

        // A discussion post counts as activity.
        await world.PostAsync(world.Editor, quiet.PotentialId, new CreateCrmDiscussionDto { Message = "Poked them" });
        var afterPost = await world.ListAsync(world.Editor, "stale=true&mine=true");
        Assert.DoesNotContain(afterPost, item => item.PotentialId == quiet.PotentialId);
    }

    [SqlServerFact]
    public async Task A_manager_changes_the_owner_but_an_editor_cannot()
    {
        await using var world = await CrmWorld.CreateAsync();
        var potential = await world.CreatePotentialAsync(world.Editor, "Hand over");
        var update = new UpdatePotentialDto
        {
            PotentialId = potential.PotentialId,
            Name = potential.Name,
            CrmStageId = potential.CrmStageId,
            Probability = potential.Probability,
            OwnerUserId = world.Manager.Id
        };

        var byEditor = await world.Harness.CrmAsync("UpdateCrmPotential", world.Editor, "PUT", "/api/crmpotentials", update);
        Assert.NotEqual(200, byEditor.Status);
        Assert.Equal(world.Editor.Id, (await world.GetAsync(world.Editor, potential.PotentialId)).OwnerUserId);

        var byManager = await world.Harness.CrmAsync("UpdateCrmPotential", world.Manager, "PUT", "/api/crmpotentials", update);
        Assert.Equal(200, byManager.Status);
        Assert.Equal(world.Manager.Id, byManager.As<PotentialDetailDto>().OwnerUserId);
    }
}
