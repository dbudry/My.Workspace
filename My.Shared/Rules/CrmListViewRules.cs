using My.Shared.Dtos.Crm;

namespace My.Shared.Rules;

/// <summary>A titled run of potentials. The list view shows one per group.</summary>
public sealed record CrmListGroup(string Title, IReadOnlyList<PotentialListItemDto> Items);

/// <summary>
/// What a user chose to see on the CRM list or board. Each user's last choice is kept in the browser.
/// </summary>
public sealed class CrmViewPrefs
{
    public string Sort { get; set; } = CrmListViewRules.SortNextAction;
    public string Group { get; set; } = CrmListViewRules.GroupNone;
    public string? StageId { get; set; }
    /// <summary>An owner's user id, <see cref="CrmListViewRules.NoOwner"/> for unowned, or empty for everyone.</summary>
    public string? OwnerId { get; set; }
    public string? OrganizationId { get; set; }
    public bool OverdueOnly { get; set; }
    public bool StaleOnly { get; set; }
    public bool MineOnly { get; set; }
    public bool FollowingOnly { get; set; }
    public bool IncludeArchived { get; set; }

    /// <summary>Fixes a saved value that is no longer valid (for example an old sort name).</summary>
    public CrmViewPrefs Normalize()
    {
        Sort = CrmListViewRules.NormalizeSort(Sort);
        Group = CrmListViewRules.NormalizeGroup(Group);
        StageId = string.IsNullOrWhiteSpace(StageId) ? null : StageId;
        OwnerId = string.IsNullOrWhiteSpace(OwnerId) ? null : OwnerId;
        OrganizationId = string.IsNullOrWhiteSpace(OrganizationId) ? null : OrganizationId;
        return this;
    }
}

/// <summary>
/// Sort, group and filter for the CRM list and board. The server returns the potentials the user may see.
/// These rules only choose which ones show and in what order.
/// </summary>
public static class CrmListViewRules
{
    public const string SortNextAction = "next";
    public const string SortCloseDate = "close";
    public const string SortAmount = "amount";
    public const string SortActivity = "activity";
    public const string SortName = "name";
    public const string SortStage = "stage";
    public const string SortAccount = "account";

    public const string GroupNone = "none";
    public const string GroupAccount = "account";
    public const string GroupOwner = "owner";
    public const string GroupStage = "stage";

    /// <summary>Owner filter value that means "no owner".</summary>
    public const string NoOwner = "none";

    public static readonly IReadOnlyList<(string Key, string Label)> SortOptions =
    [
        (SortNextAction, "Next action due"),
        (SortCloseDate, "Forecast close"),
        (SortAmount, "Amount, high first"),
        (SortActivity, "Last activity"),
        (SortName, "Name"),
        (SortAccount, "Account"),
        (SortStage, "Stage")
    ];

    public static readonly IReadOnlyList<(string Key, string Label)> GroupOptions =
    [
        (GroupNone, "No grouping"),
        (GroupAccount, "Account"),
        (GroupOwner, "Owner"),
        (GroupStage, "Stage")
    ];

    public static string NormalizeSort(string? value) =>
        SortOptions.Any(option => option.Key == value) ? value! : SortNextAction;

    public static string NormalizeGroup(string? value) =>
        GroupOptions.Any(option => option.Key == value) ? value! : GroupNone;

    /// <summary>Applies the owner, account and overdue choices. Stage, mine, stale, following and archived are server filters.</summary>
    public static List<PotentialListItemDto> Filter(
        IEnumerable<PotentialListItemDto> items,
        CrmViewPrefs prefs,
        DateTime today) =>
        items.Where(item => MatchesOwner(item, prefs.OwnerId)
                && (string.IsNullOrEmpty(prefs.OrganizationId) || item.OrganizationId == prefs.OrganizationId)
                && (!prefs.OverdueOnly || CrmNextActionRules.IsOverdue(item.NextActionDue, item.StageOutcome, today)))
            .ToList();

    /// <summary>
    /// Owner or account choices as id and name. Shows what the latest load returned plus the one the user
    /// picked, so a switch that narrows the server result (Stale only, My potentials) does not wipe a
    /// choice. <paramref name="known"/> remembers every name seen, across loads.
    /// </summary>
    public static List<KeyValuePair<string, string>> BuildChoices(
        IEnumerable<KeyValuePair<string, string>> present,
        IDictionary<string, string> known,
        string? selectedId)
    {
        var presentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in present)
        {
            known[pair.Key] = pair.Value;
            presentIds.Add(pair.Key);
        }

        return known
            .Where(pair => presentIds.Contains(pair.Key) || pair.Key == selectedId)
            .OrderBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool MatchesOwner(PotentialListItemDto item, string? ownerId)
    {
        if (string.IsNullOrEmpty(ownerId))
            return true;
        if (ownerId == NoOwner)
            return string.IsNullOrEmpty(item.OwnerUserId);
        return item.OwnerUserId == ownerId;
    }

    public static List<PotentialListItemDto> Sort(
        IEnumerable<PotentialListItemDto> items,
        string? sort,
        IReadOnlyList<string> stageOrder)
    {
        var ordered = NormalizeSort(sort) switch
        {
            SortCloseDate => items.OrderBy(item => item.ExpectedCloseDate.HasValue ? 0 : 1)
                .ThenBy(item => item.ExpectedCloseDate),
            SortAmount => items.OrderBy(item => item.Amount.HasValue ? 0 : 1)
                .ThenByDescending(item => item.Amount),
            SortActivity => items.OrderByDescending(item => item.LastActivityAt.HasValue)
                .ThenByDescending(item => item.LastActivityAt),
            SortName => items.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
            SortAccount => items.OrderBy(item => string.IsNullOrWhiteSpace(item.OrganizationName) ? 1 : 0)
                .ThenBy(item => item.OrganizationName ?? "", StringComparer.OrdinalIgnoreCase),
            SortStage => items.OrderBy(item => StageIndex(item, stageOrder)),
            _ => items.OrderBy(item => item.NextActionDue.HasValue ? 0 : 1)
                .ThenBy(item => item.NextActionDue)
        };
        return ordered.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<CrmListGroup> Group(
        IReadOnlyList<PotentialListItemDto> items,
        string? group,
        IReadOnlyList<string> stageOrder)
    {
        var key = NormalizeGroup(group);
        if (key == GroupNone)
            return [new CrmListGroup("", items)];

        string Title(PotentialListItemDto item) => key switch
        {
            GroupAccount => string.IsNullOrWhiteSpace(item.OrganizationName) ? "No account" : item.OrganizationName!,
            GroupOwner => string.IsNullOrWhiteSpace(item.OwnerName) ? "No owner" : item.OwnerName!,
            _ => item.StageName
        };

        // Items arrive already sorted, and GroupBy keeps that order inside each group.
        var groups = items.GroupBy(Title, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CrmListGroup(g.Key, g.ToList()))
            .ToList();

        return key == GroupStage
            ? groups.OrderBy(g => StageIndex(g.Items[0], stageOrder)).ToList()
            : groups.OrderBy(g => g.Title is "No account" or "No owner" ? 1 : 0)
                .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
    }

    private static int StageIndex(PotentialListItemDto item, IReadOnlyList<string> stageOrder)
    {
        for (var i = 0; i < stageOrder.Count; i++)
        {
            if (stageOrder[i] == item.CrmStageId)
                return i;
        }

        return int.MaxValue;
    }
}
