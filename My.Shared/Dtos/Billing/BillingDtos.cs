using System.Text.Json.Serialization;
using My.Shared.Serialization;

namespace My.Shared.Dtos.Billing;

public class BillingConditionDto
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Met { get; set; }
}

public class BillingDocumentDto
{
    public string BillingDocumentId { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool IsSigned { get; set; }
    public string OriginalFileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public int SizeBytes { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public string? UploadedByName { get; set; }
}

public class BillingScheduleItemDto
{
    public string? BillingScheduleItemId { get; set; }
    [JsonConverter(typeof(CalendarDateJsonConverter))]
    public DateTime ExpectedDate { get; set; } = DateTime.Today;
    public decimal ExpectedAmount { get; set; }
    public string? Milestone { get; set; }
}

/// <summary>Everything the Billing tab shows for one potential.</summary>
public class BillingDto
{
    public string PotentialId { get; set; } = "";
    /// <summary>True once anything has been saved for this potential (details, a document or a schedule).</summary>
    public bool HasRecord { get; set; }
    public string? PoNumber { get; set; }
    public string? InvoicingMethod { get; set; }
    public string? BillableContactName { get; set; }
    public string? BillableContactEmail { get; set; }
    public string? BillableContactPhone { get; set; }
    public decimal? DealAmount { get; set; }
    public List<BillingDocumentDto> Documents { get; set; } = new();
    public List<BillingScheduleItemDto> Schedule { get; set; } = new();
    public List<BillingConditionDto> Conditions { get; set; } = new();
    /// <summary>True when every condition is met, or a Manager overrode them.</summary>
    public bool IsReady { get; set; }
    public bool IsOverridden { get; set; }
    /// <summary>True when an Admin has allowed Managers to set a billing override (App Settings, CRM).</summary>
    public bool OverrideAllowed { get; set; }
    public string? OverrideReason { get; set; }
    public string? OverriddenByName { get; set; }
    public DateTimeOffset? OverriddenAt { get; set; }
}

public class SaveBillingOverrideDto
{
    public bool Enabled { get; set; }
    public string? Reason { get; set; }
}

public class SaveBillingProfileDto
{
    public string? PoNumber { get; set; }
    public string? InvoicingMethod { get; set; }
    public string? BillableContactName { get; set; }
    public string? BillableContactEmail { get; set; }
    public string? BillableContactPhone { get; set; }
}

public class UploadBillingDocumentDto
{
    public string Kind { get; set; } = "";
    public bool IsSigned { get; set; }
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string ContentBase64 { get; set; } = "";
}

public class SaveBillingScheduleDto
{
    public List<BillingScheduleItemDto> Items { get; set; } = new();
}

public class BillingReadinessDto
{
    public string PotentialId { get; set; } = "";
    public bool IsReady { get; set; }
}
