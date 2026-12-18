using Microsoft.EntityFrameworkCore;
using My.Functions.Services;
using My.Shared.Constants;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace My.Tests.Integration;

/// <summary>
/// Who gets emailed, and when, as described in Help → CRM (Discussion, tagging and replies; Following) and
/// docs/initiatives/crm.md. The real mailer runs and talks to a localhost stand-in for Azure Communication
/// Services, so these tests see the actual recipients, subjects and bodies.
/// </summary>
[Collection(CrmEndToEndCollection.Name)]
public class CrmNotificationsEndToEndTests
{
    private static async Task<CreateCrmDiscussionDto> NoteAsync(string message, params string[] tagged) =>
        await Task.FromResult(new CreateCrmDiscussionDto { Message = message, MentionedUserIds = tagged.ToList() });

    [SqlServerFact]
    public async Task A_tagged_person_is_always_emailed_even_if_they_turned_follow_emails_off()
    {
        using var mail = new FakeAcsServer();
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmFollowSystemDefault, "false");
        await world.Harness.SetFollowPreferencesAsync(world.Manager, personalDefault: null, notifyOnFollowedActivity: false);
        var potential = await world.CreatePotentialAsync(world.Editor, "Tag test");

        var posted = await world.PostAsync(world.Editor, potential.PotentialId, await NoteAsync("@Mandy Manager please look at the budget", world.Manager.Id));
        Assert.Equal(200, posted.Status);
        Assert.Null(posted.As<CrmDiscussionDto>().EmailWarning);

        var email = Assert.Single(mail.Sent);
        Assert.Equal([world.Manager.Email], email.To);
        Assert.Equal($"CRM: {potential.Name} — you were tagged", email.Subject);
        Assert.Contains(world.Editor.Name, email.Body);
        Assert.Contains("please look at the budget", email.Body);
    }

    [SqlServerFact]
    public async Task Followers_are_emailed_about_a_post_but_never_the_author_or_someone_who_opted_out()
    {
        using var mail = new FakeAcsServer();
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmFollowSystemDefault, "false");
        var potential = await world.CreatePotentialAsync(world.Editor, "Follower test");

        // Nobody follows it yet: a post sends nothing.
        await world.PostAsync(world.Editor, potential.PotentialId, await NoteAsync("First note"));
        Assert.Empty(mail.Sent);

        // The reader and the manager follow it. The manager turned the email off.
        await world.Harness.SetFollowPreferencesAsync(world.Manager, personalDefault: null, notifyOnFollowedActivity: false);
        foreach (var follower in new[] { world.Reader, world.Manager, world.Editor })
            await world.Harness.CrmAsync("SetCrmFollow", follower, "PUT", $"/api/crmpotentials/{potential.PotentialId}/follow",
                new SetCrmFollowDto { IsFollowing = true }, potential.PotentialId);

        await world.PostAsync(world.Editor, potential.PotentialId, await NoteAsync("Second note"));
        var email = Assert.Single(mail.Sent);
        Assert.Equal([world.Reader.Email], email.To);
        Assert.Equal($"CRM: {potential.Name}", email.Subject);
        Assert.Contains("Second note", email.Body);
    }

    [SqlServerFact]
    public async Task Someone_tagged_who_also_follows_gets_two_separate_emails()
    {
        using var mail = new FakeAcsServer();
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmFollowSystemDefault, "false");
        var potential = await world.CreatePotentialAsync(world.Editor, "Both channels");
        await world.Harness.CrmAsync("SetCrmFollow", world.Reader, "PUT", $"/api/crmpotentials/{potential.PotentialId}/follow",
            new SetCrmFollowDto { IsFollowing = true }, potential.PotentialId);

        await world.PostAsync(world.Editor, potential.PotentialId, await NoteAsync("@Rita Reader over to you", world.Reader.Id));

        Assert.Equal(2, mail.Sent.Count);
        Assert.All(mail.Sent, email => Assert.Equal([world.Reader.Email], email.To));
        Assert.Contains(mail.Sent, email => email.Subject.EndsWith("you were tagged"));
        Assert.Contains(mail.Sent, email => email.Subject == $"CRM: {potential.Name}");
    }

    [SqlServerFact]
    public async Task The_workspace_follow_default_applies_unless_a_person_or_a_potential_overrides_it()
    {
        using var mail = new FakeAcsServer();
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmFollowSystemDefault, "true");
        // The analyst is read-only but still a CRM user; they choose not to follow anything by default.
        await world.Harness.SetFollowPreferencesAsync(world.Analyst, personalDefault: false, notifyOnFollowedActivity: true);
        var potential = await world.CreatePotentialAsync(world.Editor, "Default on");

        // The reader sees it as followed without choosing to.
        Assert.True((await world.GetAsync(world.Reader, potential.PotentialId)).IsFollowing);
        Assert.False((await world.GetAsync(world.Analyst, potential.PotentialId)).IsFollowing);

        // The manager stops following this one potential.
        await world.Harness.CrmAsync("SetCrmFollow", world.Manager, "PUT", $"/api/crmpotentials/{potential.PotentialId}/follow",
            new SetCrmFollowDto { IsFollowing = false }, potential.PotentialId);

        await world.PostAsync(world.Editor, potential.PotentialId, await NoteAsync("Heads up"));
        var email = Assert.Single(mail.Sent);
        // The dev database can hold other CRM people (for example the local-run Dev users), who also follow by
        // default, so only the people this test created are checked.
        var mine = new[] { world.Reader.Email, world.Manager.Email, world.Editor.Email, world.Analyst.Email };
        Assert.Equal([world.Reader.Email], email.To.Where(a => mine.Contains(a)).ToList());
    }

    [SqlServerFact]
    public async Task Editing_a_potential_emails_its_owner_and_a_new_owner_gets_their_own_email()
    {
        using var mail = new FakeAcsServer();
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmFollowSystemDefault, "false");
        var potential = await world.CreatePotentialAsync(world.Editor, "Owned by the editor");
        mail.Clear();

        UpdatePotentialDto Edit(string name, string? ownerId = null) => new()
        {
            PotentialId = potential.PotentialId, Name = name, CrmStageId = potential.CrmStageId, Probability = potential.Probability,
            OrganizationId = world.Account.OrganizationId, ContactId = world.PrimaryContact.ContactId, OwnerUserId = ownerId
        };

        // The owner's own edit does not email the owner.
        await world.Harness.CrmAsync("UpdateCrmPotential", world.Editor, "PUT", "/api/crmpotentials", Edit(potential.Name + " (own edit)"));
        Assert.Empty(mail.Sent);

        // A manager's edit emails the owner with what changed.
        var renamed = potential.Name + " renamed";
        await world.Harness.CrmAsync("UpdateCrmPotential", world.Manager, "PUT", "/api/crmpotentials", Edit(renamed));
        var updated = Assert.Single(mail.Sent);
        Assert.Equal([world.Editor.Email], updated.To);
        Assert.Equal($"CRM: {renamed} updated", updated.Subject);
        Assert.Contains("->", updated.Body);
        mail.Clear();

        // Reassigning emails the new owner once (with their own subject) and not the person who did it.
        await world.Harness.CrmAsync("UpdateCrmPotential", world.Manager, "PUT", "/api/crmpotentials", Edit(renamed, world.Reader.Id));
        // A Reader (User:Crm) can be an owner only if they are an active CRM user, which they are.
        Assert.Contains(mail.Sent, email => email.To.SequenceEqual([world.Reader.Email]) && email.Subject == $"CRM: you're now the owner of {renamed}");
        Assert.DoesNotContain(mail.Sent, email => email.To.Contains(world.Manager.Email));
    }

    [SqlServerFact]
    public async Task The_daily_reminder_lists_overdue_and_due_today_for_each_owner_and_stays_off_until_enabled()
    {
        using var mail = new FakeAcsServer();
        await using var world = await CrmWorld.CreateAsync();
        var today = DateTime.Today;
        var overdue = await world.CreatePotentialAsync(world.Editor, "Reminder overdue");
        var dueToday = await world.CreatePotentialAsync(world.Editor, "Reminder today");
        var later = await world.CreatePotentialAsync(world.Editor, "Reminder later");
        var closed = await world.CreatePotentialAsync(world.Editor, "Reminder closed");
        foreach (var (potential, text, due) in new[]
                 {
                     (overdue, "Call back", today.AddDays(-3)),
                     (dueToday, "Send contract", today),
                     (later, "Check in", today.AddDays(4)),
                     (closed, "Old task", today.AddDays(-1))
                 })
        {
            await world.Harness.CrmAsync("SetCrmPotentialNextAction", world.Editor, "POST",
                $"/api/crmpotentials/{potential.PotentialId}/next-action",
                new SetNextActionDto { NextAction = text, NextActionDue = due }, potential.PotentialId);
        }
        await world.MoveAsync(world.Editor, closed.PotentialId, world.ClosedWon.CrmStageId);

        await using var scope = world.Harness.Services.CreateAsyncScope();
        var reminders = scope.ServiceProvider.GetRequiredService<CrmReminderService>();

        // Off until a global Admin turns it on.
        await world.SetSettingAsync(Constants.SettingKeys.CrmReminderEmailsEnabled, "false");
        var off = await reminders.RunAsync(today);
        Assert.False(off.Enabled);
        Assert.Empty(mail.Sent);

        await world.SetSettingAsync(Constants.SettingKeys.CrmReminderEmailsEnabled, "true");
        var run = await reminders.RunAsync(today);
        Assert.True(run.Enabled);
        Assert.Equal(0, run.Failed);

        var email = Assert.Single(mail.Sent, message => message.To.Contains(world.Editor.Email));
        Assert.Contains(overdue.Name, email.Body);
        Assert.Contains(dueToday.Name, email.Body);
        Assert.DoesNotContain(later.Name, email.Body);
        Assert.DoesNotContain(closed.Name, email.Body);
        // Overdue comes before Due today, and each potential links back to the app.
        Assert.True(email.Body.IndexOf(overdue.Name, StringComparison.Ordinal) < email.Body.IndexOf(dueToday.Name, StringComparison.Ordinal));
        Assert.Contains(overdue.PotentialId, email.Body);
    }

    [SqlServerFact]
    public async Task A_board_move_emails_the_followers_and_a_bulk_owner_change_emails_the_new_owner()
    {
        using var mail = new FakeAcsServer();
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmFollowSystemDefault, "false");
        var potential = await world.CreatePotentialAsync(world.Editor, "Moves and hands over");
        await world.Harness.CrmAsync("SetCrmFollow", world.Reader, "PUT", $"/api/crmpotentials/{potential.PotentialId}/follow",
            new SetCrmFollowDto { IsFollowing = true }, potential.PotentialId);

        await world.MoveAsync(world.Editor, potential.PotentialId, world.Proposal.CrmStageId);
        var moved = Assert.Single(mail.Sent);
        Assert.Equal([world.Reader.Email], moved.To);
        Assert.Contains("Stage", moved.Body);

        var bulk = await world.Harness.CrmAsync("BulkUpdateCrmPotentials", world.Manager, "POST", "/api/crmpotentialsbulk",
            new BulkUpdatePotentialsDto { PotentialIds = [potential.PotentialId], OwnerUserId = world.Analyst.Id });
        Assert.Equal(200, bulk.Status);
        Assert.Contains(mail.Sent, email => email.To.SequenceEqual([world.Analyst.Email]) && email.Subject.Contains("you're now the owner"));
    }
}
