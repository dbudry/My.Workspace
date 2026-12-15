using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using My.Client.Components.Crm;
using My.Client.Extensions;
using My.Client.Services;
using My.Shared.Constants;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using My.Shared.Rules;

namespace My.Client.Pages.Crm;

public partial class Pipeline
{
    private const string PrefsStorageKey = "crm.list";

    [Inject] private CrmService Crm { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private LocalStorageService LocalStorage { get; set; } = null!;
    [Inject] private ISnackbar Snackbar { get; set; } = null!;
    [Inject] private IDialogService DialogService { get; set; } = null!;
    [Inject] private IJSRuntime Js { get; set; } = null!;
    [CascadingParameter] private Task<AuthenticationState> AuthStateTask { get; set; } = null!;

    private List<PotentialListItemDto> allItems = new();
    private List<PotentialListItemDto> items = new();
    private List<CrmListGroup> groups = new();
    private List<CrmStageDto> stages = new();
    private IReadOnlyList<KeyValuePair<string, string>> owners = [];
    private IReadOnlyList<KeyValuePair<string, string>> accounts = [];
    private CrmViewPrefs prefs = new();
    private string? search;
    private int staleDays = CrmStaleRules.DefaultDays;
    private bool loading = true;
    private int loadVersion;
    private readonly Dictionary<string, string> knownOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> knownAccounts = new(StringComparer.Ordinal);
    private bool canEdit;
    private bool canManage;
    private readonly HashSet<string> selected = new(StringComparer.Ordinal);

    protected override async Task OnInitializedAsync()
    {
        var user = (await AuthStateTask).User;
        canEdit = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.Editor);
        canManage = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.Manager);
        stages = await Crm.StagesAsync() ?? new();
        staleDays = await Crm.StaleDaysAsync();
        prefs = await LoadPrefsAsync();
        await ReloadAsync();
    }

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
            // Remembering the choice is a convenience. The list works without it.
        }
    }

    private async Task OnStageChanged(string? value)
    {
        prefs.StageId = string.IsNullOrEmpty(value) ? null : value;
        await OnServerChangedAsync();
    }

    private async Task OnServerChangedAsync()
    {
        await SavePrefsAsync();
        await ReloadAsync();
    }

    private async Task OnViewChangedAsync()
    {
        await SavePrefsAsync();
        ApplyView();
    }

    private async Task ReloadAsync()
    {
        // Switches and the search box can start a load while another is still running. Only the newest
        // load may show its rows, or a slow older answer would overwrite the filter the user just chose.
        var version = ++loadVersion;
        loading = true;
        try
        {
            var loaded = await Crm.ListAllAsync(
                search, prefs.IncludeArchived, prefs.StageId, mineOnly: prefs.MineOnly, staleOnly: prefs.StaleOnly, followingOnly: prefs.FollowingOnly);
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
                loading = false;
        }
    }

    /// <summary>Owner and account choices come from what the server returned, so every choice has a match.</summary>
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
        groups = CrmListViewRules.Group(items, prefs.Group, order);

        // A row the filters hide must not stay selected, or Apply would change rows nobody can see.
        var visible = items.Select(item => item.PotentialId).ToHashSet(StringComparer.Ordinal);
        selected.RemoveWhere(id => !visible.Contains(id));
    }

    private async Task OnSearchChanged(string? value)
    {
        search = value;
        await ReloadAsync();
    }

    private int StaleDaysFor(string crmStageId)
    {
        var stage = stages.FirstOrDefault(s => s.CrmStageId == crmStageId);
        return CrmStaleRules.EffectiveStaleDays(stage?.StaleDaysOverride, staleDays);
    }

    private string StageColorHex(string crmStageId) =>
        CrmStageColorRules.Resolve(stages.FirstOrDefault(s => s.CrmStageId == crmStageId)?.ColorHex);

    private string StageCellStyle(string crmStageId) =>
        $"border-left: 4px solid {StageColorHex(crmStageId)}; padding-left: 8px;";

    private static string AccountLine(PotentialListItemDto item)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.OrganizationName)) parts.Add(item.OrganizationName!);
        if (!string.IsNullOrWhiteSpace(item.ContactName)) parts.Add(item.ContactName!);
        return parts.Count == 0 ? "No account" : string.Join(" · ", parts);
    }

    private string HeadLabel(string label, string sortKey) =>
        prefs.Sort == sortKey ? label + " ▾" : label;

    private async Task SortBy(string sortKey)
    {
        prefs.Sort = sortKey;
        await OnViewChangedAsync();
    }

    private bool AllSelected => items.Count > 0 && items.All(item => selected.Contains(item.PotentialId));

    private void OnToggle(PotentialListItemDto item, bool on)
    {
        if (on) selected.Add(item.PotentialId);
        else selected.Remove(item.PotentialId);
    }

    private void OnToggleAll(bool on)
    {
        selected.Clear();
        if (on)
        {
            foreach (var item in items)
                selected.Add(item.PotentialId);
        }
    }

    private void ClearSelection() => selected.Clear();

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
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't save the next action.");
        }
    }

    private async Task BulkAsync()
    {
        var lostReasons = await Crm.PickListAsync(Constants.API.Crm.LostReasons) ?? new();
        var owners = canManage ? await Crm.CrmUsersAsync() ?? new() : new List<CrmUserDto>();
        var parameters = new DialogParameters<CrmBulkDialog>
        {
            { dialog => dialog.Count, selected.Count },
            { dialog => dialog.Stages, stages },
            { dialog => dialog.LostReasons, lostReasons },
            { dialog => dialog.Owners, owners },
            { dialog => dialog.CanChangeOwner, canManage }
        };
        var reference = await DialogService.ShowAsync<CrmBulkDialog>(
            "Change selected potentials", parameters, new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true });
        var result = await reference.Result;
        if (result is not { Canceled: false, Data: BulkUpdatePotentialsDto dto })
            return;

        dto.PotentialIds = selected.ToList();
        try
        {
            var response = await Crm.BulkUpdateAsync(dto);
            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(ApiErrorBodyRules.Format(await response.Content.ReadAsStringAsync(), "Couldn't update the potentials."), Severity.Error);
                return;
            }

            var outcome = await response.Content.ReadFromJsonAsync<BulkPotentialsResultDto>();
            var skipped = outcome?.Skipped ?? 0;
            Snackbar.Add(
                $"{outcome?.Updated ?? 0} updated" + (skipped > 0 ? $", {skipped} skipped (archived or already there)." : "."),
                Severity.Success);
            selected.Clear();
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't update the potentials.");
        }
    }

    private async Task ExportAsync()
    {
        var csv = CrmCsvRules.Build(items, DateTime.Today, DateTimeOffset.UtcNow, StaleDaysFor);
        // A byte order mark lets Excel read the file as UTF-8.
        var bytes = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
            .Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray();
        await Js.InvokeVoidAsync("fileSave.download", Convert.ToBase64String(bytes), "text/csv", CrmCsvRules.FileName(DateTime.Today));
    }

    private string PotentialReturnQuery => $"from={Uri.EscapeDataString(Navigation.ToBaseRelativePath(Navigation.Uri))}";

    private void Open(PotentialListItemDto item) =>
        Navigation.NavigateTo($"crm/potential/{item.PotentialId}?{PotentialReturnQuery}");

    private void OnRowKey(KeyboardEventArgs args, PotentialListItemDto item)
    {
        if (args.Key is "Enter" or " ")
            Open(item);
    }
}
