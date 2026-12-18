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

    /// <summary>Potentials per page. Loading one page at a time keeps the list fast however big the CRM grows.</summary>

    private List<PotentialListItemDto> items = new();
    private List<CrmListGroup> groups = new();
    private List<CrmStageDto> stages = new();
    private IReadOnlyList<(string Key, string Text)> stageOptions = [];
    private IReadOnlyList<(string Key, string Text)> owners = [];
    private IReadOnlyList<(string Key, string Text)> accounts = [];
    private CrmListSummaryDto summary = new();
    private CrmViewPrefs prefs = new();
    private string? search;
    private int staleDays = CrmStaleRules.DefaultDays;
    private bool loading = true;
    private int loadVersion;
    private int currentPage = 1;
    private int totalPages = 1;
    private bool canEdit;
    private bool canManage;
    private readonly HashSet<string> selected = new(StringComparer.Ordinal);

    protected override async Task OnInitializedAsync()
    {
        var user = (await AuthStateTask).User;
        canEdit = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.Editor);
        canManage = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.Manager);
        stages = await Crm.StagesAsync() ?? new();
        stageOptions = stages.Select(stage => (stage.CrmStageId, stage.Name)).ToList();
        staleDays = await Crm.StaleDaysAsync();
        prefs = await LoadPrefsAsync();
        prefs.StageIds = CrmListViewRules.ResolveStageIds(prefs.StageIds, stages.Select(stage => (stage.CrmStageId, stage.Outcome)).ToList());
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

    /// <summary>Every choice (scope, stage, owner, account, sort, group, switches) comes back to the server.</summary>
    private async Task OnChangedAsync()
    {
        await SavePrefsAsync();
        currentPage = 1;
        await ReloadAsync();
    }

    private async Task OnPageChanged(int value)
    {
        currentPage = value;
        await ReloadAsync();
    }

    private async Task OnPageSizeChanged(int size)
    {
        prefs.PageSize = CrmPageSizeRules.NormalizeChoice(size);
        await SavePrefsAsync();
        currentPage = 1;
        await ReloadAsync();
    }

    // Groups the user folded up. Keyed by title, so a fold survives paging and filtering.
    private readonly HashSet<string> collapsedGroups = new(StringComparer.OrdinalIgnoreCase);

    private bool IsCollapsed(string title) => collapsedGroups.Contains(title);

    private void ToggleGroup(string title)
    {
        if (!collapsedGroups.Remove(title))
            collapsedGroups.Add(title);
    }

    private bool AllGroupsCollapsed => groups.Count > 0 && groups.All(group => collapsedGroups.Contains(group.Title));

    private void ToggleAllGroups()
    {
        if (AllGroupsCollapsed)
            collapsedGroups.Clear();
        else
            foreach (var group in groups)
                collapsedGroups.Add(group.Title);
    }

    private ListQueryParameters CurrentQuery(int pageNumber, int pageSize) => new()
    {
        PageNumber = pageNumber,
        PageSize = pageSize,
        Search = search,
        IncludeArchived = prefs.IncludeArchived,
        SortBy = prefs.Sort,
        SortDescending = prefs.SortDescending,
        GroupBy = prefs.Group
    };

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

    private async Task ReloadAsync(bool pruned = false)
    {
        // Switches and the search box can start a load while another is still running. Only the newest
        // load may show its rows, or a slow older answer would overwrite the filter the user just chose.
        var version = ++loadVersion;
        loading = true;
        try
        {
            if (prefs.MatchesNothing)
            {
                // Every stage is unchecked, so nothing can match. Do not ask the server (no stage filter means all).
                summary = new CrmListSummaryDto();
                items = [];
                groups = [];
                totalPages = 1;
                selected.Clear();
                await LoadPickersIfMissingAsync();
                return;
            }

            var query = CurrentQuery(currentPage, prefs.PageSize);
            var filter = prefs.ToFilter(DateTime.Today);
            var listTask = Crm.ListAsync(query, filter);
            var summaryTask = Crm.ListSummaryAsync(query, filter);
            await Task.WhenAll(listTask, summaryTask);
            if (version != loadVersion)
                return;

            var response = listTask.Result;
            var loadedSummary = summaryTask.Result;
            if (response == null || loadedSummary == null)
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
            if (!pruned && (!SameIds(keptOwners, prefs.OwnerIds) || !SameIds(keptAccounts, prefs.OrganizationIds)))
            {
                prefs.OwnerIds = keptOwners;
                prefs.OrganizationIds = keptAccounts;
                await SavePrefsAsync();
                await ReloadAsync(pruned: true);
                return;
            }

            // A filter that shrinks the result can leave the page number past the end. Go to the last page.
            if (response.TotalPages > 0 && currentPage > response.TotalPages)
            {
                currentPage = response.TotalPages;
                await ReloadAsync(pruned: true);
                return;
            }

            items = response.Items?.ToList() ?? [];
            totalPages = Math.Max(1, response.TotalPages);
            groups = CrmListViewRules.Group(items, prefs.Group, stages.Select(stage => stage.CrmStageId).ToList());

            // A row that left the page must not stay selected, or Apply would change rows nobody can see.
            var visible = items.Select(item => item.PotentialId).ToHashSet(StringComparer.Ordinal);
            selected.RemoveWhere(id => !visible.Contains(id));
        }
        finally
        {
            if (version == loadVersion)
                loading = false;
        }
    }

    private static List<string>? Keep(List<string>? ids, IReadOnlyList<(string Key, string Text)> options)
    {
        if (ids is { Count: 0 })
            return ids; // every box unchecked: keep "none"
        var known = ids?.Where(id => options.Any(option => option.Key == id)).ToList();
        return known; // all pruned away stays an empty pick (none), never null (all)
    }

    private static bool SameIds(List<string>? left, List<string>? right) =>
        (left ?? []).SequenceEqual(right ?? []);

    private async Task OnSearchChanged(string? value)
    {
        search = value;
        currentPage = 1;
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
        if (!string.IsNullOrWhiteSpace(item.AccountName)) parts.Add(item.AccountName!);
        if (!string.IsNullOrWhiteSpace(item.ContactName)) parts.Add(item.ContactName!);
        return parts.Count == 0 ? "No account" : string.Join(" · ", parts);
    }

    // The arrow is its own non-wrapping span so it can't drop under the header text.
    private RenderFragment HeadLabel(string label, string sortKey) => builder =>
    {
        builder.AddContent(0, label);
        if (prefs.Sort != sortKey)
            return;
        builder.OpenElement(1, "span");
        builder.AddAttribute(2, "class", "crm-sort-arrow");
        builder.AddAttribute(3, "aria-hidden", "true");
        builder.AddContent(4, prefs.SortDescending ? "\u25BC" : "\u25B2");
        builder.CloseElement();
    };

    private async Task SortBy(string sortKey)
    {
        prefs.SortBy(sortKey);
        await OnChangedAsync();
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
            var billingBlocked = outcome?.BillingBlocked ?? 0;
            Snackbar.Add(
                $"{outcome?.Updated ?? 0} updated" + (skipped > 0
                    ? $", {skipped} skipped (archived, already there, or not ready for billing)" + (billingBlocked > 0 ? $"; {billingBlocked} not ready for billing." : ".")
                    : "."),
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
        // The file holds every potential that matches, not just the page on screen.
        var loaded = await Crm.ListAllAsync(
            search, prefs.IncludeArchived, prefs.ToFilter(DateTime.Today), prefs.Sort, prefs.Group, prefs.SortDescending);
        if (loaded.Items == null)
        {
            Snackbar.Add(
                loaded.TooManyRows
                    ? "Too many potentials match to export at once. Narrow the filter."
                    : "Couldn't load the potentials to export. Try again.",
                Severity.Error);
            return;
        }

        var csv = CrmCsvRules.Build(loaded.Items, DateTime.Today, DateTimeOffset.UtcNow, StaleDaysFor);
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
