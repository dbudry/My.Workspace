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

    public const int PreviewLength = 120;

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
            $"Status ({status.StageName}): {Preview(status.Body)}",
            status.CreatedByName)));

        items.AddRange(discussions.Select(note => new CrmActivityItem(
            note.CreatedAt,
            Discussion,
            $"Discussion ({note.StageName}): {Preview(note.Message)}",
            note.AuthorName)));

        items.AddRange(attachments.Select(file => new CrmActivityItem(
            file.UploadedAt,
            Attachment,
            $"Attached {file.OriginalFileName} ({file.StageName})",
            file.UploadedByName)));

        return items.OrderByDescending(item => item.At).ToList();
    }

    public static string Preview(string? text)
    {
        var flat = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length <= PreviewLength ? flat : flat[..(PreviewLength - 1)].TrimEnd() + "…";
    }
}
