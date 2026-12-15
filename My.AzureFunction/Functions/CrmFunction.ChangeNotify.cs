using Microsoft.EntityFrameworkCore;

namespace My.Functions;

public partial class CrmFunctions
{
    /// <summary>
    /// Emails whoever should know a potential was edited: the current owner (unless they made
    /// the edit themselves, or were just notified below as the newly assigned owner) and
    /// followers — plus, separately and always regardless of follow/notify preferences, a newly
    /// assigned owner. The editor never gets emailed about their own edit.
    /// </summary>
    private async Task<string?> NotifyPotentialChangedAsync(
        string editorUserId,
        string potentialId,
        string potentialName,
        string stageName,
        string? ownerUserId,
        string? previousOwnerUserId,
        List<(string Field, string OldValue, string NewValue)> changes)
    {
        if (changes.Count == 0)
            return null;

        var editorName = await AuthorNameAsync(editorUserId);
        var who = string.IsNullOrWhiteSpace(editorName) ? "Someone" : editorName;
        var summary = string.Join(Environment.NewLine, changes.Select(c => $"- {c.Field}: {c.OldValue} -> {c.NewValue}"));
        var body = $"{who} updated {potentialName} ({stageName}):{Environment.NewLine}{Environment.NewLine}{summary}";

        var ownerChanged = !string.Equals(previousOwnerUserId, ownerUserId, StringComparison.Ordinal);
        var ownerIsEditor = string.Equals(ownerUserId, editorUserId, StringComparison.Ordinal);

        string? newOwnerWarning = null;
        if (ownerChanged && !ownerIsEditor && !string.IsNullOrEmpty(ownerUserId))
        {
            var newOwnerEmail = await db.Users.AsNoTracking()
                .Where(u => u.Id == ownerUserId && u.Email != null && u.Email != "")
                .Select(u => u.Email!)
                .FirstOrDefaultAsync();
            if (newOwnerEmail != null)
            {
                newOwnerWarning = await mailer.SendAsync(
                    [newOwnerEmail],
                    $"CRM: you're now the owner of {potentialName}",
                    $"{who} made you the owner of {potentialName} ({stageName}):{Environment.NewLine}{Environment.NewLine}{summary}");
            }
        }

        // General notify: current owner (skipped if they made the edit, or were just emailed
        // above as the newly assigned owner) plus followers — the new owner is excluded from the
        // follower batch too, so they never get both emails for the same edit.
        var recipients = new List<string>();
        if (!ownerIsEditor && !ownerChanged && !string.IsNullOrEmpty(ownerUserId))
        {
            var ownerEmail = await db.Users.AsNoTracking()
                .Where(u => u.Id == ownerUserId && u.Email != null && u.Email != "")
                .Select(u => u.Email!)
                .FirstOrDefaultAsync();
            if (ownerEmail != null)
                recipients.Add(ownerEmail);
        }
        recipients.AddRange(await FollowerEmailsAsync(potentialId, editorUserId, ownerUserId ?? ""));
        recipients = recipients.Distinct().ToList();

        string? generalWarning = null;
        if (recipients.Count > 0)
            generalWarning = await mailer.SendAsync(recipients, $"CRM: {potentialName} updated", body);

        return newOwnerWarning ?? generalWarning;
    }
}
