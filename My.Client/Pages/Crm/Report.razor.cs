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
    }

    private const string PrefsStorageKey = "crm.report.prefs";

    private static readonly (string Key, string Label)[] AvailableColumns =
    [
        ("account", "Account Name"),
        ("potential", "Potential Name"),
        ("description", "Description"),
        ("stage", "Stage"),
        ("probability", "Probability %"),
        ("amount", "Amount"),
        ("expectedRevenue", "Expected Revenue"),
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
    private string? stageFilter;
    private string? search;
    private DateTime? fromDate;
    private DateTime? toDate;
    private bool exporting;

    protected override async Task OnInitializedAsync()
    {
        stages = await Crm.StagesAsync() ?? new();

        var saved = await LocalStorage.GetItemAsync<ReportPrefs>(PrefsStorageKey);
        if (saved != null)
        {
            highlightRow = saved.HighlightRow;
            if (saved.VisibleColumns is { Length: > 0 })
                visibleColumns = saved.VisibleColumns.ToHashSet();
            columnOrder = CrmReportColumnRules.NormalizeOrder(AvailableColumns.Select(c => c.Key).ToList(), saved.ColumnOrder);
        }
    }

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
            ColumnOrder = columnOrder.ToArray()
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
        var response = await Crm.ReportAsync(new ListQueryParameters
        {
            PageNumber = state.Page + 1,
            PageSize = state.PageSize,
            Search = search
        }, stageFilter, fromDate, toDate);
        return new TableData<CrmReportRowDto>
        {
            Items = response?.Items ?? new List<CrmReportRowDto>(),
            TotalItems = response?.TotalCount ?? 0
        };
    }

    private async Task OnStageChanged(string? value)
    {
        stageFilter = value;
        await ReloadAsync();
    }

    private Task OnFromChanged(DateTime? value)
    {
        fromDate = value;
        return ReloadAsync();
    }

    private Task OnToChanged(DateTime? value)
    {
        toDate = value;
        return ReloadAsync();
    }

    private async Task ReloadAsync()
    {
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

    private static readonly (string Format, string ContentType)[] ExportContentTypes =
    [
        ("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
        ("pdf", "application/pdf")
    ];

    private async Task ExportAsync(string format)
    {
        exporting = true;
        try
        {
            if (format == "csv")
            {
                await ExportCsvAsync();
                return;
            }

            var result = await Crm.ReportExportAsync(format, highlightRow, search, stageFilter, fromDate, toDate);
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
        var loaded = await Crm.ReportAllAsync(search, stageFilter, fromDate, toDate);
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
