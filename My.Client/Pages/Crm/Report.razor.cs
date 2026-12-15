using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using My.Client.Extensions;
using My.Client.Services;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using My.Shared.Rules;

namespace My.Client.Pages.Crm;

public partial class Report
{
    private sealed class ReportPrefs
    {
        public bool HighlightRow { get; set; }
        public string[]? VisibleColumns { get; set; }
        public string[]? ColumnOrder { get; set; }
        public string? View { get; set; }
        public string? CloseSort { get; set; }
        public bool CloseSortDescending { get; set; }
    }

    private const string PrefsStorageKey = "crm.report.prefs";

    private static readonly (string Key, string Label)[] AvailableColumns =
    [
        ("account", "Account Name"),
        ("potential", "Potential Name"),
        ("description", "Description"),
        ("stage", "Stage"),
        ("probability", "Probability %"),
        ("amount", "Deal Amount"),
        ("expectedRevenue", "Forecast Amount"),
        ("closingDate", "Closing Date"),
        ("status", "Status")
    ];

    [Inject] private CrmService Crm { get; set; } = null!;
    [Inject] private ISnackbar Snackbar { get; set; } = null!;
    [Inject] private IJSRuntime Js { get; set; } = null!;
    [Inject] private LocalStorageService LocalStorage { get; set; } = null!;

    private MudTable<CrmReportRowDto>? table;
    private bool searching;
    private bool highlightRow;
    private HashSet<string> visibleColumns = AvailableColumns.Select(c => c.Key).ToHashSet();
    private List<string> columnOrder = AvailableColumns.Select(c => c.Key).ToList();
    private List<CrmStageDto> stages = new();
    // Null is every stage. An empty list is none picked, so nothing shows and nothing is asked of the server.
    private IReadOnlyCollection<string>? stageFilter;
    private bool NoStagePicked => stageFilter is { Count: 0 };
    private IReadOnlyList<string>? StageIds => stageFilter?.ToList();
    private IReadOnlyList<(string Key, string Text)> StageOptions => stages.Select(stage => (stage.CrmStageId, stage.Name)).ToList();
    private string? search;
    private DateTime? fromDate;
    private DateTime? toDate;
    private bool exporting;
    private string view = CrmCloseDateViewRules.ListView;
    private bool CloseDatesView => view == CrmCloseDateViewRules.CloseDatesView;
    private IReadOnlyList<CrmCloseDateBucket> closeBuckets = [];
    private bool loadingBuckets;
    // Close Dates view range: whole months. Starts as last month through next month.
    private DateTime closeFrom = CrmCloseDateViewRules.Range(DateTime.Today).From;
    private DateTime closeTo = CrmCloseDateViewRules.Range(DateTime.Today).To;
    private string closeSort = CrmListViewRules.SortCloseDate;
    private bool closeSortDescending;

    private string CloseSortTitle =>
        $"Sorted by {CrmCloseDateViewRules.SortOptions.First(option => option.Key == closeSort).Label.ToLowerInvariant()}, " +
        (closeSortDescending ? "descending" : "ascending") + ". Choose it again to flip.";

    protected override async Task OnInitializedAsync()
    {
        stages = await Crm.StagesAsync() ?? new();

        var saved = await LocalStorage.GetItemAsync<ReportPrefs>(PrefsStorageKey);
        if (saved != null)
        {
            highlightRow = saved.HighlightRow;
            view = CrmCloseDateViewRules.NormalizeView(saved.View);
            closeSort = CrmCloseDateViewRules.NormalizeSort(saved.CloseSort);
            closeSortDescending = saved.CloseSort != null && saved.CloseSortDescending;
            if (saved.VisibleColumns is { Length: > 0 })
                visibleColumns = saved.VisibleColumns.ToHashSet();
            columnOrder = CrmReportColumnRules.NormalizeOrder(AvailableColumns.Select(c => c.Key).ToList(), saved.ColumnOrder);
        }

        if (CloseDatesView)
            await LoadBucketsAsync();
    }

    // The server's own order is closing date, oldest first, so that header starts marked.
    private static SortDirection InitialSort(string key) => key == "closingDate" ? SortDirection.Ascending : SortDirection.None;

    private bool IsColumnVisible(string key) => visibleColumns.Contains(key);

    private IEnumerable<(string Key, string Label)> OrderedColumns =>
        columnOrder.Select(key => AvailableColumns.First(c => c.Key == key));

    private IEnumerable<(string Key, string Label)> OrderedVisibleColumns =>
        OrderedColumns.Where(c => IsColumnVisible(c.Key));

    private Task SavePrefsAsync() =>
        LocalStorage.SetItemAsync(PrefsStorageKey, new ReportPrefs
        {
            HighlightRow = highlightRow,
            VisibleColumns = visibleColumns.ToArray(),
            ColumnOrder = columnOrder.ToArray(),
            View = view,
            CloseSort = closeSort,
            CloseSortDescending = closeSortDescending
        });

    private Task OnHighlightChangedAsync(bool value)
    {
        highlightRow = value;
        return SavePrefsAsync();
    }

    private Task ToggleColumnAsync(string key, bool show)
    {
        if (show) visibleColumns.Add(key);
        else visibleColumns.Remove(key);
        return SavePrefsAsync();
    }

    private Task MoveColumnAsync(string key, int direction)
    {
        CrmReportColumnRules.Move(columnOrder, key, direction);
        return SavePrefsAsync();
    }

    private async Task<TableData<CrmReportRowDto>> LoadServerData(TableState state, CancellationToken cancellationToken)
    {
        if (NoStagePicked)
            return new TableData<CrmReportRowDto> { Items = new List<CrmReportRowDto>(), TotalItems = 0 };

        var response = await Crm.ReportAsync(new ListQueryParameters
        {
            PageNumber = state.Page + 1,
            PageSize = state.PageSize,
            Search = search,
            SortBy = string.IsNullOrEmpty(state.SortLabel) ? null : state.SortLabel,
            SortDescending = state.SortDirection == SortDirection.Descending
        }, StageIds, fromDate, toDate);
        return new TableData<CrmReportRowDto>
        {
            Items = response?.Items ?? new List<CrmReportRowDto>(),
            TotalItems = response?.TotalCount ?? 0
        };
    }

    private Task OnSearchChanged(string? value)
    {
        search = value;
        return ReloadAsync();
    }

    private async Task OnStageChanged(IReadOnlyCollection<string>? value)
    {
        stageFilter = value;
        await ReloadAsync();
    }

    private Task OnRangeChanged((DateTime? From, DateTime? To) range)
    {
        (fromDate, toDate) = range;
        if (fromDate > toDate) (fromDate, toDate) = (toDate, fromDate);
        return ReloadAsync();
    }

    // A half-made range (one end typed) is left as typed and loads nothing. Clearing both ends resets.
    private Task OnCloseRangeChanged((DateTime? From, DateTime? To) range) =>
        range.From == null && range.To == null ? ResetCloseRangeAsync()
        : range.From == null || range.To == null ? Task.CompletedTask
        : SetCloseRangeAsync(range.From.Value, range.To.Value);

    private Task SetCloseRangeAsync(DateTime from, DateTime to)
    {
        (closeFrom, closeTo) = from <= to ? (from, to) : (to, from);
        return LoadBucketsAsync();
    }

    private Task ResetCloseRangeAsync()
    {
        (closeFrom, closeTo) = CrmCloseDateViewRules.Range(DateTime.Today);
        return LoadBucketsAsync();
    }

    // Same rule as the board: choosing the sort in use flips it, a new one starts in its natural direction.
    private async Task OnCloseSortChosenAsync(string key)
    {
        if (closeSort == key)
        {
            closeSortDescending = !closeSortDescending;
        }
        else
        {
            closeSort = key;
            closeSortDescending = CrmListViewRules.DefaultDescending(key);
        }

        await SavePrefsAsync();
        await LoadBucketsAsync();
    }

    private async Task OnViewChangedAsync(string? value)
    {
        view = CrmCloseDateViewRules.NormalizeView(value);
        await SavePrefsAsync();
        if (CloseDatesView)
            await LoadBucketsAsync();
    }

    private int bucketRequest;

    private async Task LoadBucketsAsync()
    {
        var request = ++bucketRequest;
        loadingBuckets = true;
        try
        {
            var (from, to) = CrmCloseDateViewRules.NormalizeRange(closeFrom, closeTo);
            closeFrom = from;
            closeTo = to;
            var loaded = NoStagePicked
                ? new CrmReportLoadResult([], TooManyRows: false)
                : await Crm.ReportAllAsync(search, StageIds, from, to);
            if (request != bucketRequest)
                return; // a newer load started while this one ran; its result wins
            if (loaded.Items == null)
            {
                Snackbar.Add(
                    loaded.TooManyRows ? "Too many rows match to show. Narrow the filter." : "Couldn't load the report. Try again.",
                    Severity.Error);
                return;
            }

            closeBuckets = CrmCloseDateViewRules.Buckets(loaded.Items, from, to, closeSort, closeSortDescending);
        }
        finally
        {
            if (request == bucketRequest)
                loadingBuckets = false;
        }
    }

    private async Task ReloadAsync()
    {
        if (CloseDatesView)
        {
            await LoadBucketsAsync();
            return;
        }

        if (table == null) return;
        searching = true;
        try
        {
            await table.ReloadServerData();
        }
        finally
        {
            searching = false;
        }
    }

    // An export covers what the page shows: the month range in Close Dates, the closing range in List.
    private DateTime? ExportFrom => CloseDatesView ? CrmCloseDateViewRules.NormalizeRange(closeFrom, closeTo).From : fromDate;
    private DateTime? ExportTo => CloseDatesView ? CrmCloseDateViewRules.NormalizeRange(closeFrom, closeTo).To : toDate;

    private static readonly (string Format, string ContentType)[] ExportContentTypes =
    [
        ("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        ("pdf", "application/pdf")
    ];

    private async Task ExportAsync(string format)
    {
        if (NoStagePicked)
        {
            Snackbar.Add("No stages are picked, so there is nothing to export.", Severity.Warning);
            return;
        }

        exporting = true;
        try
        {
            if (format == "csv")
            {
                await ExportCsvAsync();
                return;
            }

            var result = await Crm.ReportExportAsync(format, highlightRow, search, StageIds, ExportFrom, ExportTo);
            if (result.Bytes == null)
            {
                Snackbar.Add(result.Error ?? "Couldn't export the report.", Severity.Error);
                return;
            }

            var contentType = ExportContentTypes.First(x => x.Format == format).ContentType;
            await Js.InvokeVoidAsync("fileSave.download", Convert.ToBase64String(result.Bytes), contentType,
                CrmCsvRules.ReportFileName(DateTime.Today, format));
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't export the report.");
        }
        finally
        {
            exporting = false;
        }
    }

    private async Task ExportCsvAsync()
    {
        var loaded = NoStagePicked
            ? new CrmReportLoadResult([], TooManyRows: false)
            : await Crm.ReportAllAsync(search, StageIds, ExportFrom, ExportTo);
        if (loaded.Items == null)
        {
            Snackbar.Add(
                loaded.TooManyRows
                    ? "Too many rows match to export at once. Narrow the filter."
                    : "Couldn't load the report. Try again.",
                Severity.Error);
            return;
        }

        var csv = CrmCsvRules.BuildReport(loaded.Items);
        var bytes = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
            .Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray();
        await Js.InvokeVoidAsync("fileSave.download", Convert.ToBase64String(bytes), "text/csv", CrmCsvRules.ReportFileName(DateTime.Today));
    }

    private string? RowStyle(CrmReportRowDto row) =>
        highlightRow ? $"background-color:{CrmStageColorRules.Tint(row.StageColorHex)};" : null;

    // MudTd sets its own text color via CSS class, which wins over an inherited color from the
    // <tr> regardless of specificity — so the highlighted tint's dark text has to be set per cell.
    private string CellStyle(string? extra = null) =>
        (highlightRow ? $"color:{CrmStageColorRules.TintText};" : "") + extra;

    private string StageCellStyle(CrmReportRowDto row) =>
        CellStyle(highlightRow ? "" : $"border-left: 4px solid {CrmStageColorRules.Resolve(row.StageColorHex)}; padding-left: 12px;");

}
