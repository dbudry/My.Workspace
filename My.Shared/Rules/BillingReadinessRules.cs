namespace My.Shared.Rules;

/// <summary>One billing-readiness condition and whether it is met.</summary>
public sealed record BillingCondition(string Key, string Label, bool Met);

/// <summary>
/// A potential is ready for billing when all five conditions are met. A potential must be ready before it
/// can move into a Billable stage, and the billing schedule stays locked until then.
/// </summary>
public static class BillingReadinessRules
{
    public const string AgreementDocument = "agreement";
    public const string PurchaseOrderDocument = "purchaseOrderDocument";
    public const string PoNumber = "poNumber";
    public const string BillableContact = "billableContact";
    public const string InvoicingMethod = "invoicingMethod";

    public const string KindAgreement = "Agreement";
    public const string KindPurchaseOrder = "PurchaseOrder";

    public static bool IsValidKind(string? kind) => kind is KindAgreement or KindPurchaseOrder;

    public static IReadOnlyList<BillingCondition> Evaluate(
        string? poNumber,
        string? invoicingMethod,
        string? billableContactName,
        string? billableContactEmail,
        bool hasAgreementDocument,
        bool hasPurchaseOrderDocument) =>
    [
        new(AgreementDocument, "Agreement document attached (signed or unsigned)", hasAgreementDocument),
        new(PurchaseOrderDocument, "Purchase order document attached", hasPurchaseOrderDocument),
        new(PoNumber, "PO number entered", !string.IsNullOrWhiteSpace(poNumber)),
        new(BillableContact, "Billable contact name and email entered",
            !string.IsNullOrWhiteSpace(billableContactName) && !string.IsNullOrWhiteSpace(billableContactEmail)),
        new(InvoicingMethod, "Invoicing method chosen", !string.IsNullOrWhiteSpace(invoicingMethod))
    ];

    public static bool IsReady(IEnumerable<BillingCondition> conditions) => conditions.All(condition => condition.Met);

    /// <summary>The message for a stage move that needs billing, or null when ready.</summary>
    public static string? NotReadyMessage(IEnumerable<BillingCondition> conditions)
    {
        var unmet = conditions.Where(condition => !condition.Met).Select(condition => condition.Label).ToList();
        return unmet.Count == 0
            ? null
            : "This potential isn't ready for billing yet. Still needed: " + string.Join("; ", unmet) + ".";
    }

    /// <summary>
    /// The message for a change that would leave a Billable potential not ready, or null when it stays ready.
    /// </summary>
    public static string? BillableLockMessage(IEnumerable<BillingCondition> conditions)
    {
        var notReady = NotReadyMessage(conditions);
        return notReady == null
            ? null
            : "This potential is in a Billable stage, so its billing must stay ready. Move it out of Billable first. " + notReady;
    }

    /// <summary>The schedule total compared with the deal amount. Null when nothing to compare.</summary>
    public static string? ScheduleTotalWarning(decimal? dealAmount, decimal scheduleTotal)
    {
        if (dealAmount is null or 0 || scheduleTotal == dealAmount)
            return null;
        return scheduleTotal > dealAmount
            ? $"The schedule totals {scheduleTotal:C}, which is more than the {dealAmount:C} deal amount."
            : $"The schedule totals {scheduleTotal:C}, which is less than the {dealAmount:C} deal amount.";
    }
}
