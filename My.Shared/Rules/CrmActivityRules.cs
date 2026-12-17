using My.Shared.Dtos.Crm;

namespace My.Shared.Rules;

public sealed record CrmActivityItem(DateTimeOffset At, string Kind, string Summary, string? By);

/// <summary>Merges everything that happened on a potential into one list, newest first.</summary>
public static class CrmActivityRules
{
    public const string Created = "Created";
    public const string StageChange = "Stage";
    public const string Status = "Status";
    public const string Discussion = "Discussion";
    public const string Attachment = "Attachment";

    public static IReadOnlyList<CrmActivityItem> Build(
        DateTimeOffset? createdAt,
        string? createdBy,
        IEnumerable<PotentialStageChangeDto> stageChanges,
        IEnumerable<PotentialStatusDto> statuses,
        IEnumerable<CrmDiscussionDto> discussions,
        IEnumerable<CrmAttachmentDto> attachments)
    {
        var items = new List<CrmActivityItem>();

        if (createdAt.HasValue)
            items.Add(new CrmActivityItem(createdAt.Value, Created, "Potential created", createdBy));

        items.AddRange(stageChanges.Select(change => new CrmActivityItem(
            change.ChangedAt,
            StageChange,
            string.IsNullOrWhiteSpace(change.FromStageName)
                ? $"Moved to {change.ToStageName}"
                : $"Moved from {change.FromStageName} to {change.ToStageName}",
            change.ChangedByName)));

        items.AddRange(statuses.Select(status => new CrmActivityItem(
            status.CreatedAt,
            Status,
            $"Status ({status.StageName}): {Clean(status.Body)}",
            status.CreatedByName)));

        items.AddRange(discussions.Select(note => new CrmActivityItem(
            note.CreatedAt,
            Discussion,
            $"Discussion ({note.StageName}): {Clean(note.Message)}",
            note.AuthorName)));

        items.AddRange(attachments.Select(file => new CrmActivityItem(
            file.UploadedAt,
            Attachment,
            $"Attached {file.OriginalFileName} ({file.StageName})",
            file.UploadedByName)));

        return items.OrderByDescending(item => item.At).ToList();
    }

    /// <summary>The whole text, never cut. Line breaks stay so the page can show them.</summary>
    public static string Clean(string? text) => (text ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Trim();
}
