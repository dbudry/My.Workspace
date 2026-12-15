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
    /// <summary>True when the sort runs high to low (or late to early) instead of low to high.</summary>
    public bool SortDescending { get; set; }
    /// <summary>Rows per page on the list. One of <see cref="CrmPageSizeRules.Options"/>.</summary>
    public int PageSize { get; set; } = CrmPageSizeRules.Default;
    public string Group { get; set; } = CrmListViewRules.GroupNone;
    /// <summary>
    /// Picked stages. Null means nothing was chosen yet, so the default applies
    /// (<see cref="CrmListViewRules.DefaultStageIds"/>). Empty means none are picked and nothing shows.
    /// </summary>
    public List<string>? StageIds { get; set; }
    /// <summary>Picked owners (user ids). Null means everyone; an empty list means none are picked.</summary>
    public List<string>? OwnerIds { get; set; }
    /// <summary>Picked accounts. Null or empty means all accounts.</summary>
    public List<string>? OrganizationIds { get; set; }
    public bool OverdueOnly { get; set; }
    public bool StaleOnly { get; set; }
    public bool MineOnly { get; set; }
    public bool FollowingOnly { get; set; }
    public bool IncludeArchived { get; set; }
    /// <summary>Closing date range (actual close, else forecast close). Null on either end means open-ended.</summary>
    /// <remarks>Not saved with the view: a range picked once would hide rows on later visits once its dates go stale.</remarks>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? ClosingFrom { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? ClosingTo { get; set; }

    /// <summary>
    /// Sorts by a field. Choosing the field already in use flips the direction. A different field starts in its
    /// natural direction (<see cref="CrmListViewRules.DefaultDescending"/>).
    /// </summary>
    public void SortBy(string sortKey)
    {
        var key = CrmListViewRules.NormalizeSort(sortKey);
        if (Sort == key)
        {
            SortDescending = !SortDescending;
            return;
        }

        Sort = key;
        SortDescending = CrmListViewRules.DefaultDescending(key);
    }

    /// <summary>Fixes a saved value that is no longer valid (for example an old sort name).</summary>
    public CrmViewPrefs Normalize()
    {
        Sort = CrmListViewRules.NormalizeSort(Sort);
        Group = CrmListViewRules.NormalizeGroup(Group);
        PageSize = CrmPageSizeRules.NormalizeChoice(PageSize);
        StageIds = StageIds?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        OwnerIds = CleanIds(OwnerIds);
        OrganizationIds = CleanIds(OrganizationIds);
        if (ClosingFrom > ClosingTo)
            (ClosingFrom, ClosingTo) = (ClosingTo, ClosingFrom);
        return this;
    }

    // Null is "all". An empty list is "none" and stays empty, so unchecking every box never turns into "all".
    private static List<string>? CleanIds(List<string>? ids) =>
        ids?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// True when a menu has every box unchecked, so no potential can match. Pages must not ask the server then:
    /// an empty filter on the wire means "no filter", which would show everything.
    /// </summary>
    public bool MatchesNothing =>
        StageIds is { Count: 0 }
        || OwnerIds is { Count: 0 }
        || OrganizationIds is { Count: 0 };

    /// <summary>The filter to send to the server for this view.</summary>
    public CrmListFilter ToFilter(DateTime today) => new()
    {
        StageIds = StageIds,
        OwnerIds = OwnerIds,
        OrganizationIds = OrganizationIds,
        Mine = MineOnly,
        Stale = StaleOnly,
        Following = FollowingOnly,
        Overdue = OverdueOnly,
        Today = today,
        ClosingFrom = ClosingFrom?.Date,
        ClosingTo = ClosingTo?.Date
    };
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

    public static readonly IReadOnlyList<(string Key, string Label)> SortOptions =
    [
        (SortNextAction, "Next action due"),
        (SortCloseDate, "Forecast close"),
        (SortAmount, "Amount"),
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

    /// <summary>
    /// The stages shown until the user picks otherwise: every stage except Closed Lost.
    /// Listing the stages (instead of excluding an outcome) lets the Stage menu show them as plain checkboxes.
    /// </summary>
    public static List<string> DefaultStageIds(IEnumerable<(string StageId, string Outcome)> stages) =>
        stages.Where(stage => stage.Outcome != CrmStageRules.ClosedLost)
            .Select(stage => stage.StageId)
            .ToList();

    /// <summary>
    /// The stages to use for a saved choice. Nothing saved, or a saved list whose stages were all deleted,
    /// gives the default. An empty saved list stays empty (the user unchecked every stage).
    /// </summary>
    public static List<string> ResolveStageIds(
        IReadOnlyList<string>? saved, IReadOnlyList<(string StageId, string Outcome)> stages)
    {
        if (saved == null)
            return DefaultStageIds(stages);
        var known = saved.Where(id => stages.Any(stage => stage.StageId == id)).ToList();
        return known.Count == 0 && saved.Count > 0 ? DefaultStageIds(stages) : known;
    }

    /// <summary>Amount and last activity start with the biggest or latest first. Everything else starts low to high.</summary>
    public static bool DefaultDescending(string? sortKey) => sortKey is SortAmount or SortActivity;

    public static string NormalizeSort(string? value) =>
        SortOptions.Any(option => option.Key == value) ? value! : SortNextAction;

    public static string NormalizeGroup(string? value) =>
        GroupOptions.Any(option => option.Key == value) ? value! : GroupNone;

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
            GroupAccount => string.IsNullOrWhiteSpace(item.AccountName) ? "No account" : item.AccountName!,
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
