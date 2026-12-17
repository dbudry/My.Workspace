using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using My.DAL.Data;
using My.Shared.Constants;
using My.Shared.Rules;

namespace My.Functions.Services;

/// <summary>
/// Emails each potential owner the open potentials whose next action is due today or overdue.
/// One email per owner per run. A failure for one owner never stops the others.
/// </summary>
public sealed class CrmReminderService
{
    private readonly ApplicationDbContext db;
    private readonly CrmDiscussionMailer mailer;
    private readonly ILogger<CrmReminderService> logger;

    public CrmReminderService(
        ApplicationDbContext db,
        CrmDiscussionMailer mailer,
        ILogger<CrmReminderService> logger)
    {
        this.db = db;
        this.mailer = mailer;
        this.logger = logger;
    }

    public sealed record RunResult(bool Enabled, int Owners, int Sent, int Failed);

    public async Task<RunResult> RunAsync(DateTime today, CancellationToken cancellationToken = default)
    {
        var setting = await db.AppSettings.AsNoTracking()
            .Where(s => s.Key == Constants.SettingKeys.CrmReminderEmailsEnabled)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken);
        if (!CrmReminderRules.IsEnabled(setting))
        {
            logger.LogInformation("CRM reminder emails are off.");
            return new RunResult(false, 0, 0, 0);
        }

        var tomorrow = today.Date.AddDays(1);
        var rows = await db.Potentials.AsNoTracking()
            .Where(p => p.IsActive
                && !p.IsArchived
                && p.OwnerUserId != null
                && p.NextActionDue != null
                && p.NextActionDue < tomorrow
                && p.Stage!.Outcome == CrmStageRules.Open)
            .Select(p => new
            {
                p.OwnerUserId,
                p.PotentialId,
                p.Name,
                OrganizationName = p.Organization != null ? p.Organization.Name : null,
                p.NextAction,
                p.NextActionDue,
                StageOutcome = p.Stage != null ? p.Stage.Outcome : null
            })
            .ToListAsync(cancellationToken);

        var byOwner = rows
            .Where(row => CrmReminderRules.IsIncluded(row.NextActionDue, row.StageOutcome, today))
            .GroupBy(row => row.OwnerUserId!, StringComparer.Ordinal)
            .ToList();
        if (byOwner.Count == 0)
            return new RunResult(true, 0, 0, 0);

        var ownerIds = byOwner.Select(group => group.Key).ToList();
        var owners = await db.Users.AsNoTracking()
            .Where(user => ownerIds.Contains(user.Id) && user.IsActive && !user.IsArchived)
            .Select(user => new { user.Id, user.FirstName, user.LastName, user.Email })
            .ToDictionaryAsync(user => user.Id, StringComparer.Ordinal, cancellationToken);

        var baseUrl = Environment.GetEnvironmentVariable("PublicBaseUrl");
        var domain = string.IsNullOrWhiteSpace(baseUrl)
            ? ExpensePublicLinkRules.ProductionBaseUrl
            : baseUrl.Trim().TrimEnd('/');

        int sent = 0, failed = 0;
        foreach (var group in byOwner)
        {
            if (!owners.TryGetValue(group.Key, out var owner) || string.IsNullOrWhiteSpace(owner.Email))
                continue;

            try
            {
                var items = group
                    .Select(row => new CrmReminderItem(
                        row.PotentialId, row.Name, row.OrganizationName, row.NextAction, row.NextActionDue!.Value))
                    .ToList();
                var name = UserDisplayNameRules.Resolve(owner.FirstName, owner.LastName, owner.Email);
                var warning = await mailer.SendAsync(
                    [owner.Email],
                    CrmReminderRules.Subject(items, today),
                    CrmReminderRules.PlainText(name, items, today, domain),
                    cancellationToken);
                if (warning == null) sent++; else failed++;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "CRM reminder email failed for owner {OwnerId}.", group.Key);
            }
        }

        logger.LogInformation("CRM reminder emails. Owners={Owners} Sent={Sent} Failed={Failed}", byOwner.Count, sent, failed);
        return new RunResult(true, byOwner.Count, sent, failed);
    }
}
