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

    private List<PotentialListItemDto> allItems = new();
    private List<PotentialListItemDto> items = new();
    private List<CrmStageDto> stages = new();
    private List<string> lostReasons = new();
    private IReadOnlyList<KeyValuePair<string, string>> owners = [];
    private IReadOnlyList<KeyValuePair<string, string>> accounts = [];
    private CrmViewPrefs prefs = new();
    private int staleDays = CrmStaleRules.DefaultDays;
    private string? search;
    private bool loading = true;
    private bool pendingContainerRefresh;
    private int loadVersion;
    private readonly Dictionary<string, string> knownOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> knownAccounts = new(StringComparer.Ordinal);
    private bool canEdit;

    protected override async Task OnInitializedAsync()
    {
        var user = (await AuthStateTask).User;
        canEdit = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.Editor);
        stages = await Crm.StagesAsync() ?? new();
        lostReasons = await Crm.PickListAsync(Constants.API.Crm.LostReasons) ?? new();
        staleDays = await Crm.StaleDaysAsync();
        prefs = await LoadPrefsAsync();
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

    private async Task OnServerChangedAsync()
    {
        await SavePrefsAsync();
        await ReloadAsync(showLoader: true);
    }

    private async Task OnViewChangedAsync()
    {
        await SavePrefsAsync();
        ApplyView();
        container?.Refresh();
    }

    private void BuildChoices()
    {
        owners = CrmListViewRules.BuildChoices(
            allItems
                .Where(item => !string.IsNullOrEmpty(item.OwnerUserId))
                .Select(item => new KeyValuePair<string, string>(item.OwnerUserId!, item.OwnerName ?? item.OwnerUserId!)),
            knownOwners,
            prefs.OwnerId);
        accounts = CrmListViewRules.BuildChoices(
            allItems
                .Where(item => !string.IsNullOrEmpty(item.OrganizationId))
                .Select(item => new KeyValuePair<string, string>(item.OrganizationId!, item.OrganizationName ?? item.OrganizationId!)),
            knownAccounts,
            prefs.OrganizationId);

        // A saved owner or account this browser has not seen yet has no name to show. Drop it.
        if (!string.IsNullOrEmpty(prefs.OwnerId) && prefs.OwnerId != CrmListViewRules.NoOwner
            && owners.All(pair => pair.Key != prefs.OwnerId))
            prefs.OwnerId = null;
        if (!string.IsNullOrEmpty(prefs.OrganizationId) && accounts.All(pair => pair.Key != prefs.OrganizationId))
            prefs.OrganizationId = null;
    }

    private void ApplyView()
    {
        var order = stages.Select(stage => stage.CrmStageId).ToList();
        var filtered = CrmListViewRules.Filter(allItems, prefs, DateTime.Today);
        items = CrmListViewRules.Sort(filtered, prefs.Sort, order);
    }

    private Task OnSearchChanged(string? value)
    {
        search = value;
        return ReloadAsync(showLoader: true);
    }

    private async Task ReloadAsync(bool showLoader)
    {
        // Only the newest load may show its cards, or a slow older answer would overwrite the filter
        // the user just chose.
        var version = ++loadVersion;
        if (showLoader)
            loading = true;
        try
        {
            var loaded = await Crm.ListAllAsync(
                search, includeArchived: false, stage: null, mineOnly: prefs.MineOnly, staleOnly: prefs.StaleOnly, followingOnly: prefs.FollowingOnly);
            if (version != loadVersion)
                return;
            if (loaded.Items == null)
            {
                Snackbar.Add(
                    loaded.TooManyRows
                        ? "Too many potentials match to load at once. Narrow the filter."
                        : "Couldn't load the potentials. Try the filter again.",
                    Severity.Error);
                return;
            }

            allItems = loaded.Items;
            BuildChoices();
            ApplyView();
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
