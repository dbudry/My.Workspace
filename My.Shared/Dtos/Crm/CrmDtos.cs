using My.Shared.Rules;
using System.Text.Json.Serialization;
using My.Shared.Serialization;

namespace My.Shared.Dtos.Crm;

public class CrmStageDto
{
    public string CrmStageId { get; set; } = "";
    public string Name { get; set; } = "";
    public int DefaultProbability { get; set; }
    public string Outcome { get; set; } = "";
    public int SortOrder { get; set; }
    /// <summary>Null uses the module's default "Stale potentials" days.</summary>
    public int? StaleDaysOverride { get; set; }
    /// <summary>One of <see cref="CrmStageColorRules.Palette"/>'s hex values, or null for no color.</summary>
    public string? ColorHex { get; set; }
}

public class CreateCrmStageDto
{
    public string Name { get; set; } = "";
    public int DefaultProbability { get; set; }
    public string Outcome { get; set; } = "";
    public int? StaleDaysOverride { get; set; }
    public string? ColorHex { get; set; }
}

public class UpdateCrmStageDto : CreateCrmStageDto
{
    public string CrmStageId { get; set; } = "";
}

public class ReorderCrmStagesDto
{
    public List<string> StageIds { get; set; } = new();
}

public class CrmRelationshipTypeDto
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}

public class SaveCrmRelationshipTypesDto
{
    public List<CrmRelationshipTypeDto> Types { get; set; } = new();
}

/// <summary>A name-only list, used for lost reasons and sources.</summary>
public class SaveCrmPickListDto
{
    public List<string> Items { get; set; } = new();
}

/// <summary>An active, unarchived user with a CRM role (any of User/Editor/Manager/Analyst).</summary>
public class CrmUserDto
{
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Email { get; set; }
}

/// <summary>Days without activity before an open potential is stale.</summary>
public class CrmStaleSettingsDto
{
    public int Days { get; set; } = CrmStaleRules.DefaultDays;
}

/// <summary>Whether Expected Revenue keeps itself in sync with Amount x Probability.</summary>
public class CrmAutoCalculateSettingsDto
{
    public bool Enabled { get; set; } = true;
}

/// <summary>Follow/subscribe settings any CRM-scoped user may read, to render their own preferences.</summary>
public class CrmFollowSettingsDto
{
    public bool SystemDefault { get; set; }
}

public class CrmContactRefDto
{
    public string ContactId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Email { get; set; }
    public string? PhoneNumber { get; set; }
}

/// <summary>Count and money totals for one set of potentials.</summary>
public class CrmListTotalsDto
{
    public int Count { get; set; }
    public decimal Total { get; set; }
    public decimal Weighted { get; set; }
}

public class CrmStageTotalsDto : CrmListTotalsDto
{
    public string CrmStageId { get; set; } = "";
}

public class CrmListChoiceDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

/// <summary>What the list and board show above the rows: totals for the whole filter, plus the owner and account pickers.</summary>
public class CrmListSummaryDto : CrmListTotalsDto
{
    public List<CrmStageTotalsDto> Stages { get; set; } = [];
    /// <summary>Every owner with a potential, regardless of the current filter, so a picker never loses a choice.</summary>
    public List<CrmListChoiceDto> Owners { get; set; } = [];
    public List<CrmListChoiceDto> Organizations { get; set; } = [];
}

public class PotentialListItemDto
{
    public string PotentialId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? OrganizationId { get; set; }
    public string? OrganizationName { get; set; }
    /// <summary>The department inside the organization, when the account is one.</summary>
    public string? DepartmentId { get; set; }
    public string? DepartmentName { get; set; }
    /// <summary>What the list, board and report show: the organization, or "Organization - Department".</summary>
    public string? AccountName { get; set; }
    public string? ContactId { get; set; }
    public string? ContactName { get; set; }
    public string CrmStageId { get; set; } = "";
    public string StageName { get; set; } = "";
    public string StageOutcome { get; set; } = "";
    /// <summary>The stage's position in the pipeline. The server sorts and groups by it.</summary>
    public int StageSortOrder { get; set; }
    public int Probability { get; set; }
    public decimal? Amount { get; set; }
    public decimal? ExpectedRevenue { get; set; }
    /// <summary>True once a person has typed directly into Expected Revenue; it then stops auto-calculating.</summary>
    public bool ExpectedRevenueIsManual { get; set; }
    [JsonConverter(typeof(NullableCalendarDateJsonConverter))]
    public DateTime? ExpectedCloseDate { get; set; }
    public string? NextAction { get; set; }
    [JsonConverter(typeof(NullableCalendarDateJsonConverter))]
    public DateTime? NextActionDue { get; set; }
    public string? OwnerUserId { get; set; }
    public string? OwnerName { get; set; }
    public string? Source { get; set; }
    public string? LostReason { get; set; }
    /// <summary>Newest of the last edit, status, discussion post or attachment.</summary>
    public DateTimeOffset? LastActivityAt { get; set; }
    public bool IsArchived { get; set; }
    /// <summary>Whether the requesting user follows this potential (effective, not just an explicit override).</summary>
    public bool IsFollowing { get; set; }
}

public class SetCrmFollowDto
{
    public bool IsFollowing { get; set; }
}

public class PotentialDetailDto : PotentialListItemDto
{
    public string? Description { get; set; }
    [JsonConverter(typeof(NullableCalendarDateJsonConverter))]
    public DateTime? ActualCloseDate { get; set; }
    public string? RelationshipType { get; set; }
    /// <summary>Contacts besides the main one, in display order. Filled on the detail response only.</summary>
    public List<CrmContactRefDto> AdditionalContacts { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>Stage moves, newest first. Filled on the detail response only.</summary>
    public List<PotentialStageChangeDto> StageChanges { get; set; } = new();
    public string? CreatedByName { get; set; }
    public string? ModifiedByName { get; set; }
    public List<PotentialStatusDto> Statuses { get; set; } = new();
    public List<CrmDiscussionDto> Discussions { get; set; } = new();
    public List<CrmAttachmentDto> Attachments { get; set; } = new();
    /// <summary>Set when this save notified the owner/followers/new owner but one of those sends failed.</summary>
    public string? EmailWarning { get; set; }
}

public class CreatePotentialDto
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string CrmStageId { get; set; } = "";
    public int Probability { get; set; }
    public decimal? Amount { get; set; }
    public decimal? ExpectedRevenue { get; set; }
    public bool ExpectedRevenueIsManual { get; set; }
    [JsonConverter(typeof(NullableCalendarDateJsonConverter))]
    public DateTime? ExpectedCloseDate { get; set; }
    [JsonConverter(typeof(NullableCalendarDateJsonConverter))]
    public DateTime? ActualCloseDate { get; set; }
    public string? NextAction { get; set; }
    [JsonConverter(typeof(NullableCalendarDateJsonConverter))]
    public DateTime? NextActionDue { get; set; }
    public string? OrganizationId { get; set; }
    /// <summary>Optional. Must be a department of <see cref="OrganizationId"/>.</summary>
    public string? DepartmentId { get; set; }
    public string? ContactId { get; set; }
    /// <summary>Other contacts on the potential besides <see cref="ContactId"/>, in display order. They must belong to the same organization.</summary>
    public List<string> AdditionalContactIds { get; set; } = new();
    /// <summary>Null leaves the contact's type unchanged. Blank clears it.</summary>
    public string? RelationshipType { get; set; }
    /// <summary>Optional. Must be a name from the Sources list.</summary>
    public string? Source { get; set; }
    /// <summary>Required when the stage outcome is Closed Lost. Must be a name from the Lost reasons list.</summary>
    public string? LostReason { get; set; }
}

public class UpdatePotentialDto : CreatePotentialDto
{
    public string PotentialId { get; set; } = "";
    /// <summary>Null or blank keeps the current owner. Only a CRM Manager can change it.</summary>
    public string? OwnerUserId { get; set; }
}

public class SetPotentialArchivedDto
{
    public bool IsArchived { get; set; }
}

public class PotentialStatusDto
{
    public string PotentialStatusId { get; set; } = "";
    public string PotentialId { get; set; } = "";
    public string CrmStageId { get; set; } = "";
    public string StageName { get; set; } = "";
    [JsonConverter(typeof(CalendarDateJsonConverter))]
    public DateTime StatusDate { get; set; }
    public string Body { get; set; } = "";
    public string? CreatedByName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class PotentialStageChangeDto
{
    public string? FromStageName { get; set; }
    public string ToStageName { get; set; } = "";
    public DateTimeOffset ChangedAt { get; set; }
    public string? ChangedByName { get; set; }
}

public class CreatePotentialStatusDto
{
    public string CrmStageId { get; set; } = "";
    [JsonConverter(typeof(CalendarDateJsonConverter))]
    public DateTime StatusDate { get; set; }
    public string Body { get; set; } = "";
}

public class CrmDiscussionDto
{
    public string CrmDiscussionId { get; set; } = "";
    public string PotentialId { get; set; } = "";
    public string CrmStageId { get; set; } = "";
    public string StageName { get; set; } = "";
    public string? AuthorName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Message { get; set; } = "";
    /// <summary>Null for a top-level comment. Set for a reply — the parent is always top-level (one level only).</summary>
    public string? ParentCrmDiscussionId { get; set; }
    /// <summary>Flagged by the author as needing a look.</summary>
    public bool NeedsAttention { get; set; }
    public List<CrmDiscussionMentionDto> Mentions { get; set; } = new();
    /// <summary>Set on the create response when the comment was saved and an email was not sent.</summary>
    public string? EmailWarning { get; set; }
}

public class CrmDiscussionMentionDto
{
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset? ViewedAt { get; set; }
}

public class CreateCrmDiscussionDto
{
    public string Message { get; set; } = "";
    public string? ParentCrmDiscussionId { get; set; }
    public bool NeedsAttention { get; set; }
    public List<string> MentionedUserIds { get; set; } = new();
}

public class CrmAttachmentDto
{
    public string CrmAttachmentId { get; set; } = "";
    public string PotentialId { get; set; } = "";
    public string CrmStageId { get; set; } = "";
    public string StageName { get; set; } = "";
    public string OriginalFileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public int SizeBytes { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public string? UploadedByName { get; set; }
}

public class UploadCrmAttachmentDto
{
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string ContentBase64 { get; set; } = "";
    public string? CrmStageId { get; set; }
}

/// <summary>Sets or clears a potential's next action. Both fields blank clears it.</summary>
public class SetNextActionDto
{
    public string? NextAction { get; set; }
    [JsonConverter(typeof(NullableCalendarDateJsonConverter))]
    public DateTime? NextActionDue { get; set; }
}

/// <summary>Moves several potentials to a stage and/or gives them an owner.</summary>
public class BulkUpdatePotentialsDto
{
    public List<string> PotentialIds { get; set; } = new();
    /// <summary>Blank leaves the stage alone.</summary>
    public string? CrmStageId { get; set; }
    /// <summary>Required when the target stage outcome is Closed Lost.</summary>
    public string? LostReason { get; set; }
    /// <summary>Blank leaves the owner alone. Only a CRM Manager can change owners.</summary>
    public string? OwnerUserId { get; set; }
}

public class BulkPotentialsResultDto
{
    public int Updated { get; set; }
    public int Skipped { get; set; }
    /// <summary>How many of the skipped potentials were left in place because they are not ready for billing.</summary>
    public int BillingBlocked { get; set; }
}

/// <summary>Moves a potential to another stage from the pipeline board.</summary>
public class MovePotentialStageDto
{
    public string CrmStageId { get; set; } = "";
    /// <summary>Required when the target stage outcome is Closed Lost.</summary>
    public string? LostReason { get; set; }
}

public class MoveCrmAttachmentStageDto
{
    public string CrmStageId { get; set; } = "";
}

public class CrmAttachmentContentDto
{
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string ContentBase64 { get; set; } = "";
}

public class CrmReportRowDto
{
    public string PotentialId { get; set; } = "";
    public string? AccountName { get; set; }
    public string PotentialName { get; set; } = "";
    public string? Description { get; set; }
    public string StageName { get; set; } = "";
    public string? StageColorHex { get; set; }
    public int Probability { get; set; }
    public decimal? Amount { get; set; }
    public decimal? ExpectedRevenue { get; set; }
    [JsonConverter(typeof(NullableCalendarDateJsonConverter))]
    public DateTime? ClosingDate { get; set; }
    public string? Status { get; set; }
    public bool Overdue { get; set; }
    public bool Stale { get; set; }
}

public class CrmDashboardStageDto
{
    public string CrmStageId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Outcome { get; set; } = "";
    public int SortOrder { get; set; }
    public string? ColorHex { get; set; }
    public int Count { get; set; }
    public decimal ForecastRevenue { get; set; }
    public decimal ExpectedRevenue { get; set; }
}

public class CrmDashboardForecastDto
{
    public string Label { get; set; } = "";
    public int Count { get; set; }
    public decimal ForecastRevenue { get; set; }
    public decimal ExpectedRevenue { get; set; }
}

public class CrmDashboardDto
{
    public List<CrmDashboardStageDto> Stages { get; set; } = new();
    /// <summary>Open potentials, amount times probability.</summary>
    public decimal OpenExpectedRevenue { get; set; }
    public int OpenCount { get; set; }
    /// <summary>Open potentials, amounts added up as entered.</summary>
    public decimal OpenForecastRevenue { get; set; }
    public int WonCount { get; set; }
    public int LostCount { get; set; }
    /// <summary>Won share of won plus lost, in percent. Null until something closes.</summary>
    public decimal? WinRatePercent { get; set; }
    public decimal? AverageDaysToClose { get; set; }
    public int OverdueCount { get; set; }
    public int StaleCount { get; set; }
    /// <summary>The stale threshold in days that StaleCount used.</summary>
    public int StaleDays { get; set; } = CrmStaleRules.DefaultDays;
    public List<CrmDashboardForecastDto> ForecastByMonth { get; set; } = new();
}
