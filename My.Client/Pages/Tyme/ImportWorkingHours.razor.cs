using System.Dynamic;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using MiniExcelLibs;
using MudBlazor;
using My.Client.Models;
using My.Client.Services;
using My.Shared.Constants;
using My.Shared.Dtos.TimeSubmission;
using My.Shared.Dtos.TrackedTask;
using My.Shared.Rules;
using static My.Shared.Rules.WorkingHoursImportRules;

namespace My.Client.Pages.Tyme;

/// <summary>
/// Import a WorkingHours export (XLSX or CSV) as tracked tasks. Parsing and the
/// row → entry rules live in <see cref="WorkingHoursImportRules"/>; this page only does I/O:
/// read the file, load projects/submissions/existing entries for the checks, then POST each
/// accepted row to the normal create endpoint, so every server rule still applies.
/// </summary>
public partial class ImportWorkingHours : IDisposable
{
    private const long MaxFileBytes = 5 * 1024 * 1024;

    private enum Phase { Upload, Review, Importing, Done }

    private enum RowStatus
    {
        Ready,
        Error,
        OverLimit,
        SubmittedMonth,
        AlreadyInTyme,
        RepeatedInFile,
    }

    private sealed class PlannedRow
    {
        public required ImportRow Row { get; init; }
        public RowStatus Status { get; set; }
        public string StatusText { get; set; } = "";
        public bool Include { get; set; }

        /// <summary>UTC start for the create call; null when the local time could not be converted.</summary>
        public DateTime? StartUtc { get; set; }

        /// <summary>Tyme refuses a row the user cannot override (unreadable, locked month).</summary>
        public bool CanInclude => Status is not (RowStatus.Error or RowStatus.SubmittedMonth);
    }

    private sealed record FailedRow(int RowNumber, string Name, string Reason);

    [Inject] private IHttpClientFactory ClientFactory { get; set; } = null!;
    [Inject] private ProjectsCache ProjectsCache { get; set; } = null!;
    [Inject] private TrackedTasksClient TrackedTasksClient { get; set; } = null!;
    [Inject] private UserSettingsService SettingsService { get; set; } = null!;
    [Inject] private ISnackbar Snackbar { get; set; } = null!;

    private Phase phase = Phase.Upload;
    private bool isBusy;
    private string? fileName;
    private string? fileError;
    private IReadOnlyList<string> fileWarnings = [];

    private List<PlannedRow> plan = [];
    private IReadOnlyList<Project> projects = [];
    private Dictionary<string, string?> projectByTask = new(StringComparer.OrdinalIgnoreCase);
    private List<string> taskLabels = [];
    private TimeZoneInfo timeZone = TimeZoneInfo.Utc;

    private HashSet<(int Year, int Month)> submittedMonths = [];
    private HashSet<string> existingKeys = [];

    private int importedCount;
    private List<FailedRow> failedRows = [];
    private int progressDone;
    private int progressTotal;
    private CancellationTokenSource? importCts;
    private bool wasCancelled;

    private IEnumerable<PlannedRow> Included => plan.Where(p => p.Include && p.CanInclude);

    private TimeSpan DurationFor(PlannedRow p) =>
        EffectiveDuration(p.Row, capOverLimit: p.Include);

    private double IncludedHours => Included.Sum(p => DurationFor(p).TotalHours);

    private int CountOf(RowStatus status) => plan.Count(p => p.Status == status);

    // ------------------------------------------------------------------ review filters

    private const string NoProjectKey = "__none__";

    private MudTable<PlannedRow>? reviewTable;
    private RowStatus? statusFilter;
    private string? projectFilter;
    private bool problemsOnly;

    private static bool NeedsAttention(PlannedRow p) =>
        p.Status != RowStatus.Ready || p.Row.Warnings.Count > 0;

    private string ProjectKey(PlannedRow p) =>
        projectByTask.TryGetValue(p.Row.TaskLabel, out var id) && id is not null ? id : NoProjectKey;

    private IReadOnlyList<PlannedRow> VisiblePlan =>
        plan.Where(p =>
                (statusFilter is null || p.Status == statusFilter)
                && (projectFilter is null || ProjectKey(p) == projectFilter)
                && (!problemsOnly || NeedsAttention(p)))
            .ToList();

    private IEnumerable<(string Key, string Label, int Count)> ProjectFilterOptions =>
        plan.GroupBy(ProjectKey)
            .Select(g => (Key: g.Key,
                          Label: g.Key == NoProjectKey
                              ? "No project"
                              : projects.FirstOrDefault(x => x.ProjectId == g.Key)?.DisplayName ?? "(unknown)",
                          Count: g.Count()))
            .OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase);

    private void OnStatusFilterChanged(RowStatus? value) { statusFilter = value; ResetPage(); }
    private void OnProjectFilterChanged(string? value) { projectFilter = value; ResetPage(); }
    private void OnProblemsOnlyChanged(bool value) { problemsOnly = value; ResetPage(); }

    private void ResetPage() => reviewTable?.NavigateTo(0);

    private string ProjectLabel(PlannedRow p) =>
        projectByTask.TryGetValue(p.Row.TaskLabel, out var id) && id is not null
            ? projects.FirstOrDefault(x => x.ProjectId == id)?.DisplayName ?? "(unknown)"
            : "No project";

    // ------------------------------------------------------------------ upload

    private async Task OnFileChosenAsync(InputFileChangeEventArgs e)
    {
        var file = e.File;
        if (file is null) return;

        fileError = null;
        isBusy = true;
        StateHasChanged();

        try
        {
            var extension = Path.GetExtension(file.Name).ToLowerInvariant();
            if (extension is not (".xlsx" or ".csv"))
            {
                fileError = "Choose the .xlsx or .csv file exported from WorkingHours.";
                return;
            }

            await using var upload = file.OpenReadStream(MaxFileBytes);
            using var buffer = new MemoryStream();
            await upload.CopyToAsync(buffer);
            buffer.Position = 0;

            var parsed = Parse(ReadRows(buffer, extension));
            if (parsed.FileErrors.Count > 0)
            {
                fileError = string.Join(" ", parsed.FileErrors);
                return;
            }

            if (parsed.Rows.Count == 0)
            {
                fileError = "The file has no time entries.";
                return;
            }

            fileName = file.Name;
            await PrepareReviewAsync(parsed.Rows);
        }
        catch (IOException)
        {
            fileError = $"That file is larger than {MaxFileBytes / 1024 / 1024} MB — is it really a WorkingHours export?";
        }
        catch (Exception ex)
        {
            fileError = $"Could not read the file: {ex.Message}";
        }
        finally
        {
            isBusy = false;
        }
    }

    private static List<IReadOnlyDictionary<string, object?>> ReadRows(Stream stream, string extension)
    {
        var type = extension == ".csv" ? ExcelType.CSV : ExcelType.XLSX;
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var raw in MiniExcel.Query(stream, useHeaderRow: true, excelType: type))
        {
            var cells = (IDictionary<string, object?>)(ExpandoObject)raw;
            rows.Add(new Dictionary<string, object?>(cells));
        }

        return rows;
    }

    // ------------------------------------------------------------------ review

    private async Task PrepareReviewAsync(IReadOnlyList<ImportRow> rows)
    {
        await SettingsService.GetSettingsAsync();
        timeZone = SettingsService.GetTimeZoneInfo();

        var client = ClientFactory.CreateClient(Constants.API.ClientName);
        var projectsTask = ProjectsCache.LookupActiveAsync();
        var submissionsTask = client.GetFromJsonAsync<List<TimeSubmissionDto>>(Constants.API.TimeSubmission.Get);

        var valid = rows.Where(r => !r.HasErrors).ToList();
        Task<List<TrackedTask>>? existingTask = null;
        if (valid.Count > 0)
        {
            var from = valid.Min(r => r.StartLocal).Date.AddDays(-1);
            var to = valid.Max(r => r.StartLocal).Date.AddDays(2);
            existingTask = TrackedTasksClient.LoadRangeAsync(from, to);
        }

        projects = await projectsTask;
        submittedMonths = ((await submissionsTask) ?? [])
            .Select(s => (s.Year, s.Month)).ToHashSet();

        existingKeys = [];
        if (existingTask is not null)
        {
            foreach (var t in await existingTask)
            {
                if (t.IsAllDay || !t.EndDate.HasValue) continue;
                existingKeys.Add(DuplicateKey(SettingsService.ConvertFromUserTime(t.StartDate), t.Duration));
            }
        }

        var candidates = projects
            .Select(p => new ProjectCandidate(p.ProjectId, p.Name, p.DisplayName, p.Slug))
            .ToList();
        taskLabels = rows.Select(r => r.TaskLabel).Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
        projectByTask = taskLabels.ToDictionary(
            l => l, l => SuggestProjectId(l, candidates), StringComparer.OrdinalIgnoreCase);

        plan = BuildPlan(rows);
        statusFilter = null;
        projectFilter = null;
        problemsOnly = false;
        phase = Phase.Review;
    }

    private List<PlannedRow> BuildPlan(IReadOnlyList<ImportRow> rows)
    {
        var seen = new Dictionary<string, int>();
        var result = new List<PlannedRow>(rows.Count);

        foreach (var row in rows)
        {
            var planned = new PlannedRow { Row = row };
            result.Add(planned);

            if (row.HasErrors)
            {
                planned.Status = RowStatus.Error;
                planned.StatusText = string.Join(" ", row.Errors);
                continue;
            }

            if (!TryToUtc(row.StartLocal, out var startUtc))
            {
                planned.Status = RowStatus.Error;
                planned.StatusText = "Start falls in a daylight-saving gap in your time zone.";
                continue;
            }

            planned.StartUtc = startUtc;

            // The month Tyme will file the entry under is the UTC start's month.
            if (submittedMonths.Contains((startUtc.Year, startUtc.Month)))
            {
                planned.Status = RowStatus.SubmittedMonth;
                planned.StatusText = $"{startUtc:MMMM yyyy} is already submitted, so it is locked.";
                continue;
            }

            // An over-limit row is saved capped, so match (and later detect) it by the capped duration.
            var key = DuplicateKey(startUtc, EffectiveDuration(row, capOverLimit: true));
            if (existingKeys.Contains(key))
            {
                planned.Status = RowStatus.AlreadyInTyme;
                planned.StatusText = "An entry with this start and duration already exists.";
            }
            else if (seen.TryGetValue(key, out var firstRow))
            {
                planned.Status = RowStatus.RepeatedInFile;
                planned.StatusText = $"Same start and duration as row {firstRow} in this file.";
            }
            else if (row.IsOverLimit)
            {
                planned.Status = RowStatus.OverLimit;
                planned.StatusText = "Over 23 h 59 m, which Tyme cannot store. Tick to import it capped at 23:59.";
            }
            else
            {
                planned.Status = RowStatus.Ready;
                planned.StatusText = row.Warnings.Count > 0 ? string.Join(" ", row.Warnings) : "Ready";
            }

            seen.TryAdd(key, row.RowNumber);
            planned.Include = planned.Status == RowStatus.Ready;
        }

        return result;
    }

    private bool TryToUtc(DateTime local, out DateTime utc)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (timeZone.IsInvalidTime(unspecified))
        {
            utc = default;
            return false;
        }

        utc = TimeZoneInfo.ConvertTimeToUtc(unspecified, timeZone);
        return true;
    }

    private void OnProjectChanged(string taskLabel, string? projectId)
    {
        projectByTask[taskLabel] = projectId;
    }

    private void SetInclude(PlannedRow row, bool include)
    {
        if (row.CanInclude) row.Include = include;
    }

    private void IncludeAllReady()
    {
        foreach (var p in plan) p.Include = p.Status == RowStatus.Ready;
    }

    private void CapAllOverLimit()
    {
        foreach (var p in plan.Where(p => p.Status == RowStatus.OverLimit)) p.Include = true;
    }

    private void StartOver()
    {
        phase = Phase.Upload;
        fileName = null;
        fileError = null;
        plan = [];
        failedRows = [];
        importedCount = 0;
        wasCancelled = false;
    }

    // ------------------------------------------------------------------ import

    private async Task ImportAsync()
    {
        var toImport = Included.ToList();
        if (toImport.Count == 0) return;

        importCts = new CancellationTokenSource();
        phase = Phase.Importing;
        progressDone = 0;
        progressTotal = toImport.Count;
        importedCount = 0;
        failedRows = [];
        wasCancelled = false;
        StateHasChanged();

        var client = ClientFactory.CreateClient(Constants.API.ClientName);

        foreach (var planned in toImport)
        {
            if (importCts.IsCancellationRequested)
            {
                wasCancelled = true;
                break;
            }

            var row = planned.Row;
            var projectId = projectByTask.TryGetValue(row.TaskLabel, out var id) ? id : null;
            var dto = new CreateTrackedTaskDto
            {
                Details = row.Name,
                StartDate = DateTime.SpecifyKind(planned.StartUtc!.Value, DateTimeKind.Utc),
                Duration = DurationFor(planned),
                IsAllDay = false,
                ProjectId = string.IsNullOrEmpty(projectId) ? null : projectId,
            };

            try
            {
                var response = await client.PostAsJsonAsync(Constants.API.TrackedTask.Create, dto);
                if (response.IsSuccessStatusCode)
                {
                    importedCount++;
                    // A second import of the same file must see this entry as already present.
                    existingKeys.Add(DuplicateKey(dto.StartDate, dto.Duration));
                }
                else
                {
                    var body = (await response.Content.ReadAsStringAsync()).Trim();
                    failedRows.Add(new FailedRow(row.RowNumber, row.Name,
                        ApiErrorBodyRules.Format(body, $"HTTP {(int)response.StatusCode}")));
                }
            }
            catch (Exception ex)
            {
                failedRows.Add(new FailedRow(row.RowNumber, row.Name, ex.Message));
            }

            progressDone++;
            StateHasChanged();
        }

        importCts.Dispose();
        importCts = null;
        phase = Phase.Done;

        if (failedRows.Count == 0 && !wasCancelled)
            Snackbar.Add($"Imported {importedCount} entries.", Severity.Success);
    }

    private void CancelImport() => importCts?.Cancel();

    /// <summary>Leaving the page stops an import that is still running.</summary>
    public void Dispose() => importCts?.Cancel();

    private static Color StatusColor(RowStatus status) => status switch
    {
        RowStatus.Ready => Color.Success,
        RowStatus.Error => Color.Error,
        RowStatus.SubmittedMonth => Color.Error,
        RowStatus.OverLimit => Color.Warning,
        _ => Color.Default,
    };

    private static string StatusLabel(RowStatus status) => status switch
    {
        RowStatus.Ready => "Ready",
        RowStatus.Error => "Error",
        RowStatus.SubmittedMonth => "Locked",
        RowStatus.OverLimit => "Too long",
        RowStatus.AlreadyInTyme => "Exists",
        RowStatus.RepeatedInFile => "Repeated",
        _ => "",
    };
}
