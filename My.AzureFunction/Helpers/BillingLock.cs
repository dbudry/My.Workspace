using Microsoft.EntityFrameworkCore;
using My.DAL.Data;
using My.Shared.Rules;

namespace My.Functions.Helpers;

/// <summary>A potential in a Billable stage must stay ready for billing.</summary>
public static class BillingLock
{
    /// <summary>
    /// Why a change would leave a Billable potential not ready, or null. <paramref name="newDetails"/> are the values about
    /// to be saved (null keeps the saved ones); <paramref name="excludeDocumentId"/> is a document about to be deleted.
    /// A Manager override counts as ready unless <paramref name="ignoreOverride"/> is set.
    /// </summary>
    public static async Task<string?> ProblemAsync(
        ApplicationDbContext db,
        string potentialId,
        (string? PoNumber, string? InvoicingMethod, string? ContactName, string? ContactEmail)? newDetails,
        string? excludeDocumentId,
        bool ignoreOverride = false)
    {
        var outcome = await db.Potentials.AsNoTracking()
            .Where(p => p.PotentialId == potentialId)
            .Select(p => p.Stage!.Outcome)
            .FirstOrDefaultAsync();
        if (!string.Equals(outcome, CrmStageRules.Billable, StringComparison.Ordinal))
            return null;
        if (!ignoreOverride
            && await db.BillingProfiles.AsNoTracking().AnyAsync(p => p.PotentialId == potentialId && p.ReadinessOverride))
            return null;

        var saved = await db.BillingProfiles.AsNoTracking()
            .Where(p => p.PotentialId == potentialId)
            .Select(p => new
            {
                p.PoNumber,
                p.InvoicingMethod,
                p.BillableContactName,
                p.BillableContactEmail,
                HasAgreement = p.Documents.Any(d => d.Kind == BillingReadinessRules.KindAgreement && d.BillingDocumentId != excludeDocumentId),
                HasPo = p.Documents.Any(d => d.Kind == BillingReadinessRules.KindPurchaseOrder && d.BillingDocumentId != excludeDocumentId)
            })
            .FirstOrDefaultAsync();

        var conditions = BillingReadinessRules.Evaluate(
            newDetails is { } details ? details.PoNumber : saved?.PoNumber,
            newDetails is { } d2 ? d2.InvoicingMethod : saved?.InvoicingMethod,
            newDetails is { } d3 ? d3.ContactName : saved?.BillableContactName,
            newDetails is { } d4 ? d4.ContactEmail : saved?.BillableContactEmail,
            saved?.HasAgreement ?? false,
            saved?.HasPo ?? false);

        return BillingReadinessRules.BillableLockMessage(conditions);
    }
}
