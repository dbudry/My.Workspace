using Microsoft.Azure.Functions.Worker;
using My.Functions.Services;

namespace My.Functions;

/// <summary>
/// Daily CRM reminder: owners are emailed their due and overdue next actions
/// when a CRM Manager has the setting on.
/// </summary>
public class CrmReminderFunction(CrmReminderService reminders)
{
    // Runs daily at 13:00 UTC, the start of the US working day.
    [Function("SendCrmNextActionReminders")]
    public Task RunAsync([TimerTrigger("0 0 13 * * *")] TimerInfo timer, CancellationToken cancellationToken) =>
        reminders.RunAsync(DateTime.UtcNow.Date, cancellationToken);
}
