using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using My.Client.Components.Crm;
using My.Client.Extensions;
using My.Client.Services;
using My.Shared.Constants;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using My.Shared.Rules;

namespace My.Client.Pages.Crm;

public partial class Board
{
    [Inject] private CrmService Crm { get; set; } = null!;
    [Inject] private ISnackbar Snackbar { get; set; } = null!;
    [Inject] private IDialogService DialogService { get; set; } = null!;
    [Inject] private LocalStorageService LocalStorage { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [CascadingParameter] private Task<AuthenticationState> AuthStateTask { get; set; } = null!;

    private string PotentialReturnQuery => $"from={Uri.EscapeDataString(Navigation.ToBaseRelativePath(Navigation.Uri))}";

    private MudDropContainer<PotentialListItemDto>? container;
    private const string PrefsStorageKey = "crm.board";

    /// <summary>Cards loaded per column at first and for each "Show more". Keeps the board fast with hundreds of potentials.</summary>
    private const int ColumnPageSize = 25;

    private List<PotentialListItemDto> items = new();
    private List<CrmStageDto> stages = new();
    private List<string> lostReasons = new();
    private IReadOnlyList<(string Key, string Text)> stageOptions = [];
    private IReadOnlyList<(string Key, string Text)> owners = [];
    private IReadOnlyList<(string Key, string Text)> accounts = [];
    private CrmListSummaryDto summary = new();
    private readonly Dictionary<string, int> columnPages = new(StringComparer.Ordinal);
    private readonly HashSet<string> loadingColumns = new(StringComparer.Ordinal);
    private CrmViewPrefs prefs = new();
    private int staleDays = CrmStaleRules.DefaultDays;
    private string? search;
    private bool loading = true;
    private bool pendingContainerRefresh;
    private int loadVersion;
    private bool canEdit;

    protected override async Task OnInitializedAsync()
    {
        var user = (await AuthStateTask).User;
        canEdit = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.Editor);
        stages = await Crm.StagesAsync() ?? new();
        stageOptions = stages.Select(stage => (stage.CrmStageId, stage.Name)).ToList();
        lostReasons = await Crm.PickListAsync(Constants.API.Crm.LostReasons) ?? new();
        staleDays = await Crm.StaleDaysAsync();
        prefs = await LoadPrefsAsync();
        prefs.StageIds = CrmListViewRules.ResolveStageIds(prefs.StageIds, stages.Select(stage => (stage.CrmStageId, stage.Outcome)).ToList());
        await ReloadAsync(showLoader: true);
    }

    private static bool InStage(PotentialListItemDto item, string zone) =>
        string.Equals(item.CrmStageId, zone, StringComparison.Ordinal);

    private bool CanDropHere(PotentialListItemDto item, string zone) => canEdit;

    private async Task<CrmViewPrefs> LoadPrefsAsync()
    {
        try
        {
            return (await LocalStorage.GetItemAsync<CrmViewPrefs>(PrefsStorageKey) ?? new CrmViewPrefs()).Normalize();
        }
        catch
        {
            return new CrmViewPrefs();
        }
    }

    private async Task SavePrefsAsync()
    {
        try
        {
            await LocalStorage.SetItemAsync(PrefsStorageKey, prefs);
        }
        catch
        {
            // Remembering the choice is a convenience. The board works without it.
        }
    }

    private async Task OnChangedAsync()
    {
        await SavePrefsAsync();
        await ReloadAsync(showLoader: true);
    }

    /// <summary>The columns to show: the checked stages.</summary>
    private List<CrmStageDto> VisibleStages =>
        stages.Where(stage => prefs.StageIds?.Contains(stage.CrmStageId) == true).ToList();

    private ListQueryParameters CurrentQuery(int page, int pageSize) => new()
    {
        PageNumber = page,
        PageSize = pageSize,
        Search = search,
        IncludeArchived = false,
        SortBy = prefs.Sort,
        SortDescending = prefs.SortDescending
    };

    private CrmListTotalsDto TotalsFor(string stageId) =>
        summary.Stages.FirstOrDefault(row => row.CrmStageId == stageId) ?? new CrmStageTotalsDto { CrmStageId = stageId };

    private int LoadedFor(string stageId) => items.Count(item => item.CrmStageId == stageId);

    private Task OnSearchChanged(string? value)
    {
        search = value;
        return ReloadAsync(showLoader: true);
    }

    private static List<string>? Keep(List<string>? ids, IReadOnlyList<(string Key, string Text)> options)
    {
        if (ids is { Count: 0 })
            return ids; // every box unchecked: keep "none"
        var known = ids?.Where(id => options.Any(option => option.Key == id)).ToList();
        return known; // all pruned away stays an empty pick (none), never null (all)
    }

    /// <summary>
    /// The Owner and Account menus fill from the server. When every box is unchecked no list request is made, so
    /// ask once without a filter, or the menus stay empty and nothing could be checked again.
    /// </summary>
    private async Task LoadPickersIfMissingAsync()
    {
        if (owners.Count > 0 || accounts.Count > 0)
            return;
        var all = await Crm.ListSummaryAsync(CurrentQuery(1, 1), new CrmListFilter());
        if (all == null)
            return;
        owners = all.Owners.Select(choice => (choice.Id, choice.Name)).ToList();
        accounts = all.Organizations.Select(choice => (choice.Id, choice.Name)).ToList();
    }

    private async Task ReloadAsync(bool showLoader, bool pruned = false)
    {
        // Only the newest load may show its cards, or a slow older answer would overwrite the filter
        // the user just chose.
        var version = ++loadVersion;
        if (showLoader)
            loading = true;
        try
        {
            var filter = prefs.ToFilter(DateTime.Today);
            var columns = VisibleStages;
            if (columns.Count == 0 || prefs.MatchesNothing)
            {
                // No column to show. Asking the server with no stage filter would return everything.
                summary = new CrmListSummaryDto();
                items = [];
                columnPages.Clear();
                await LoadPickersIfMissingAsync();
                return;
            }

            var summaryTask = Crm.ListSummaryAsync(CurrentQuery(1, 1), filter);
            var columnTasks = columns
                .Select(stage => Crm.ListAsync(CurrentQuery(1, ColumnPageSize), filter.OnlyStage(stage.CrmStageId)))
                .ToList();
            await Task.WhenAll(columnTasks.Cast<Task>().Append(summaryTask));
            if (version != loadVersion)
                return;

            var loadedSummary = summaryTask.Result;
            if (loadedSummary == null || columnTasks.Any(task => task.Result == null))
            {
                Snackbar.Add("Couldn't load the potentials. Try the filter again.", Severity.Error);
                return;
            }

            summary = loadedSummary;
            owners = loadedSummary.Owners.Select(choice => (choice.Id, choice.Name)).ToList();
            accounts = loadedSummary.Organizations.Select(choice => (choice.Id, choice.Name)).ToList();

            // A saved owner or account that no longer has a potential has nothing to show. Drop it, then load again.
            var keptOwners = Keep(prefs.OwnerIds, owners);
            var keptAccounts = Keep(prefs.OrganizationIds, accounts);
            if (!pruned && (!(keptOwners ?? []).SequenceEqual(prefs.OwnerIds ?? [])
                            || !(keptAccounts ?? []).SequenceEqual(prefs.OrganizationIds ?? [])))
            {
                prefs.OwnerIds = keptOwners;
                prefs.OrganizationIds = keptAccounts;
                await SavePrefsAsync();
                await ReloadAsync(showLoader, pruned: true);
                return;
            }

            items = columnTasks.SelectMany(task => task.Result!.Items ?? []).ToList();
            columnPages.Clear();
            foreach (var stage in columns)
                columnPages[stage.CrmStageId] = 1;
        }
        finally
        {
            if (version == loadVersion)
            {
                loading = false;
                // Refresh() rebuilds the drop container's zone map from the Items parameter as
                // currently bound. That binding only updates on the next render, so refreshing
                // here would still see the previous (pre-reload) list. Defer to OnAfterRenderAsync.
                pendingContainerRefresh = true;
            }
        }
    }

    /// <summary>Loads the next page of one column and adds its cards below the ones already there.</summary>
    private async Task ShowMoreAsync(CrmStageDto stage)
    {
        if (!loadingColumns.Add(stage.CrmStageId))
            return;
        var version = loadVersion;
        try
        {
            var next = columnPages.GetValueOrDefault(stage.CrmStageId, 1) + 1;
            var response = await Crm.ListAsync(
                CurrentQuery(next, ColumnPageSize), prefs.ToFilter(DateTime.Today).OnlyStage(stage.CrmStageId));
            if (response == null)
            {
                Snackbar.Add("Couldn't load more potentials.", Severity.Error);
                return;
            }

            // A reload while this ran replaced every column. Its cards would be stale here.
            if (version != loadVersion)
                return;

            var known = items.Select(item => item.PotentialId).ToHashSet(StringComparer.Ordinal);
            items = items.Concat((response.Items ?? []).Where(item => !known.Contains(item.PotentialId))).ToList();
            columnPages[stage.CrmStageId] = next;
            pendingContainerRefresh = true;
        }
        finally
        {
            loadingColumns.Remove(stage.CrmStageId);
        }
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (!pendingContainerRefresh)
            return;
        pendingContainerRefresh = false;
        container?.Refresh();
    }

    private async Task OnItemDroppedAsync(MudItemDropInfo<PotentialListItemDto> drop)
    {
        var item = drop.Item;
        var target = stages.FirstOrDefault(stage => stage.CrmStageId == drop.DropzoneIdentifier);
        if (item == null || target == null || !canEdit || !CrmBoardRules.IsMove(item.CrmStageId, target.CrmStageId))
        {
            container?.Refresh();
            return;
        }

        string? lostReason = null;
        if (CrmBoardRules.NeedsLostReason(target.Outcome))
        {
            lostReason = await AskLostReasonAsync(item.Name);
            if (lostReason == null)
            {
                container?.Refresh();
                return;
            }
        }

        try
        {
            var response = await Crm.MoveStageAsync(item.PotentialId, new MovePotentialStageDto
            {
                CrmStageId = target.CrmStageId,
                LostReason = lostReason
            });
            if (response.IsSuccessStatusCode)
            {
                Snackbar.Add($"\"{item.Name}\" moved to {target.Name}.", Severity.Success);
            }
            else
            {
                var body = await response.Content.ReadAsStringAsync();
                Snackbar.Add(ApiErrorBodyRules.Format(body, "Couldn't move the potential."), Severity.Error);
            }
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't move the potential.");
        }

        await ReloadAsync(showLoader: false);
    }

    private async Task EditNextActionAsync(PotentialListItemDto item)
    {
        var parameters = new DialogParameters<CrmNextActionDialog>
        {
            { dialog => dialog.PotentialName, item.Name },
            { dialog => dialog.CurrentNextAction, item.NextAction },
            { dialog => dialog.CurrentDue, item.NextActionDue }
        };
        var reference = await DialogService.ShowAsync<CrmNextActionDialog>(
            "Next action", parameters, new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true });
        var result = await reference.Result;
        if (result is not { Canceled: false, Data: SetNextActionDto dto })
            return;

        try
        {
            var response = await Crm.SetNextActionAsync(item.PotentialId, dto);
            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(ApiErrorBodyRules.Format(await response.Content.ReadAsStringAsync(), "Couldn't save the next action."), Severity.Error);
                return;
            }

            Snackbar.Add("Next action saved.", Severity.Success);
            await ReloadAsync(showLoader: false);
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't save the next action.");
        }
    }

    private async Task<string?> AskLostReasonAsync(string potentialName)
    {
        var parameters = new DialogParameters<CrmLostReasonDialog>
        {
            { dialog => dialog.PotentialName, potentialName },
            { dialog => dialog.Reasons, lostReasons }
        };
        var dialogReference = await DialogService.ShowAsync<CrmLostReasonDialog>(
            "Lost reason",
            parameters,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true });
        var result = await dialogReference.Result;
        return result is { Canceled: false, Data: string reason } && !string.IsNullOrWhiteSpace(reason) ? reason : null;
    }

    private int StaleDaysFor(string crmStageId)
    {
        var stage = stages.FirstOrDefault(s => s.CrmStageId == crmStageId);
        return CrmStaleRules.EffectiveStaleDays(stage?.StaleDaysOverride, staleDays);
    }
}
