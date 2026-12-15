using My.Shared.Dtos.Billing;
using My.Shared.Rules;
using My.Shared.Validation;
using Xunit;

namespace My.Tests.Rules;

public class BillingReadinessRulesTests
{
    [Fact]
    public void BillableLockMessage_is_null_when_ready_and_names_what_is_missing_otherwise()
    {
        var ready = BillingReadinessRules.Evaluate("PO-1", "Postal mail", "Ann", "ann@example.com", true, true);
        Assert.Null(BillingReadinessRules.BillableLockMessage(ready));

        var noPo = BillingReadinessRules.Evaluate("PO-1", "Postal mail", "Ann", "ann@example.com", true, false);
        var message = BillingReadinessRules.BillableLockMessage(noPo);
        Assert.NotNull(message);
        Assert.Contains("Billable stage", message);
        Assert.Contains("Purchase order document attached", message);
    }

    [Fact]
    public void Evaluate_AllMet_IsReady()
    {
        var conditions = BillingReadinessRules.Evaluate("PO-1", "Email", "Ann", "ann@example.com", true, true);
        Assert.Equal(5, conditions.Count);
        Assert.True(BillingReadinessRules.IsReady(conditions));
        Assert.Null(BillingReadinessRules.NotReadyMessage(conditions));
    }

    [Theory]
    [InlineData(null, "Email", "Ann", "a@example.com", true, true, BillingReadinessRules.PoNumber)]
    [InlineData("PO", " ", "Ann", "a@example.com", true, true, BillingReadinessRules.InvoicingMethod)]
    [InlineData("PO", "Email", "Ann", null, true, true, BillingReadinessRules.BillableContact)]
    [InlineData("PO", "Email", "", "a@example.com", true, true, BillingReadinessRules.BillableContact)]
    [InlineData("PO", "Email", "Ann", "a@example.com", false, true, BillingReadinessRules.AgreementDocument)]
    [InlineData("PO", "Email", "Ann", "a@example.com", true, false, BillingReadinessRules.PurchaseOrderDocument)]
    public void Evaluate_OneMissing_NotReady(string? po, string? method, string? name, string? email, bool agreement, bool poDoc, string unmetKey)
    {
        var conditions = BillingReadinessRules.Evaluate(po, method, name, email, agreement, poDoc);
        Assert.False(BillingReadinessRules.IsReady(conditions));
        Assert.Equal([unmetKey], conditions.Where(c => !c.Met).Select(c => c.Key));
        Assert.NotNull(BillingReadinessRules.NotReadyMessage(conditions));
    }

    [Theory]
    [InlineData(100, 100, false)]
    [InlineData(100, 90, true)]
    [InlineData(100, 110, true)]
    public void ScheduleTotalWarning_ComparesToDealAmount(double deal, double total, bool warns) =>
        Assert.Equal(warns, BillingReadinessRules.ScheduleTotalWarning((decimal)deal, (decimal)total) != null);

    [Fact]
    public void ScheduleTotalWarning_NoDealAmount_NoWarning() =>
        Assert.Null(BillingReadinessRules.ScheduleTotalWarning(null, 50));

    [Fact]
    public void Validators_RejectBadInput()
    {
        Assert.False(new SaveBillingProfileDtoValidator().Validate(new SaveBillingProfileDto { BillableContactEmail = "nope" }).IsValid);
        Assert.True(new SaveBillingProfileDtoValidator().Validate(new SaveBillingProfileDto { BillableContactEmail = "a@example.com" }).IsValid);
        Assert.False(new UploadBillingDocumentDtoValidator().Validate(
            new UploadBillingDocumentDto { Kind = "Other", FileName = "a.pdf", ContentBase64 = "AA==" }).IsValid);
        Assert.True(new UploadBillingDocumentDtoValidator().Validate(
            new UploadBillingDocumentDto { Kind = "Agreement", FileName = "a.pdf", ContentBase64 = "AA==" }).IsValid);
        Assert.False(new SaveBillingScheduleDtoValidator().Validate(new SaveBillingScheduleDto
        {
            Items = [new BillingScheduleItemDto { ExpectedAmount = -1 }]
        }).IsValid);
    }

    [Fact]
    public void Override_needs_a_reason_only_when_turned_on()
    {
        var validator = new SaveBillingOverrideDtoValidator();
        Assert.False(validator.Validate(new SaveBillingOverrideDto { Enabled = true }).IsValid);
        Assert.True(validator.Validate(new SaveBillingOverrideDto { Enabled = true, Reason = "Imported history" }).IsValid);
        Assert.True(validator.Validate(new SaveBillingOverrideDto { Enabled = false }).IsValid);
    }
}
