using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using System.Threading;
using MudBlazor;
using System.Net.Http.Json;
using System.Text;
using My.Client.Extensions;
using My.Client.Models;
using My.Client.Models.Dashboard;
using My.Client.Models.Paging;
using My.Client.Services;
using My.Shared.Dtos.Analytics;
using My.Shared.Dtos.Paging;
using My.Shared.Dtos.Project;
using My.Shared.Dtos.TrackedTask;
using My.Shared.Constants;
using My.Shared.Rules;

namespace My.Client.Pages.Tyme
{
    public partial class Reports
    {
        private List<TrackedTask> allTasks = new();
        private List<TrackedTask> filteredTasks = new();
        private List<TrackedTask> taskDetailRows = new();
        private List<Project> projects = new();

        private DateTime? dateFrom;
        private DateTime? dateTo;
        private Project? selectedProject;
        private bool isLoading = true;
        private int loadedPageCount;
        private int loadedRowCount;
        private int loadedTotalCount;

        /// <summary>
        /// Only when the total exceeds one page does the load actually loop across
        /// multiple requests — otherwise it's a single round trip and loadedRowCount
        /// would never move until the one request finishes, so the UI shouldn't frame
        /// it as "0 of N" incrementing progress.
        /// </summary>
        private bool IsMultiPageTeamLoad => loadedTotalCount > Constants.API.Analytics.TeamReportsPageSize;
        private CancellationTokenSource? loadCts;
        private bool canViewTeamReports;
        private string currentUserId = string.Empty;
        private HashSet<string> selectedUserIds = new();
        private bool selectAllEmployeesChecked;
        private bool selectNoneEmployeesChecked;
        private string employeeSearchText = "";
        private List<UserOption> userOptions = new();
        private EmployeeTimeDisplayMode displayMode = EmployeeTimeDisplayMode.Both;

        private const int SummaryTabIndex = 0;
        private const int DetailsTabIndex = 1;
        private const string ActiveTabStorageKey = "reports.activeTab";

        private const string ProjectMixAxisStorageKey = "reports.projectMixAxis";
        private const string ProjectMixValueModeStorageKey = "reports.projectMixValueMode";
        private const string DailyHoursAxisStorageKey = "reports.dailyHoursAxis";
        private const string DailyHoursValueModeStorageKey = "reports.dailyHoursValueMode";

        /// <summary>0 = Summary (analytics), 1 = Details (grid). Matches Management's tab layout.
        /// Persisted per user via LocalStorage so the page reopens on whichever tab they left.</summary>
        private int activeReportTab;

        private string totalTimeFormatted = "00:00";
        private string topProjectName = "None";
        private string avgPerDayFormatted = "00:00";
        private string durationTotalFormatted = "0h";

        /// <summary>Flat per-project totals for the filtered range, built once per filter
        /// change in <see cref="ApplyClientFiltersAsync"/> via <see cref="ComputeRawProjectData"/>.
        /// Both the "Time by Project" doughnut and the Daily Hours breakdown re-pivot this
        /// (or, for Daily Hours, the raw tasks) via <see cref="ChartPivotRules"/> so all
        /// three group and color identically.</summary>
        private List<ProjectDataItem> rawProjectData = new();
        private List<ProjectDataItem> pivotedProjectChartData = new();
        private string[]? projectMixPalette;
        private List<ChartSeries<double>> dailySeries = new();
        private string[] dailyLabels = Array.Empty<string>();
        private ChartOptions dailyChartOptions = new();

        private ChartAxis _projectMixAxis = ChartAxis.Organization;
        private ChartAxis projectMixAxis
        {
            get => _projectMixAxis;
            set
            {
                if (_projectMixAxis == value) return;
                _projectMixAxis = value;
                RebuildProjectMixChartFields();
                _ = LocalStorage.SetItemAsync(ProjectMixAxisStorageKey, value.ToString());
                StateHasChanged();
            }
        }

        private ChartValueMode _projectMixValueMode = ChartValueMode.Percent;
        private ChartValueMode projectMixValueMode
        {
            get => _projectMixValueMode;
            set
            {
                if (_projectMixValueMode == value) return;
                _projectMixValueMode = value;
                _ = LocalStorage.SetItemAsync(ProjectMixValueModeStorageKey, value.ToString());
                StateHasChanged();
            }
        }

        private string ProjectMixAxisLabel => ChartPivotRules.AxisLabel(projectMixAxis);

        private ChartAxis _dailyHoursAxis = ChartAxis.Organization;
        private ChartAxis dailyHoursAxis
        {
            get => _dailyHoursAxis;
            set
            {
                if (_dailyHoursAxis == value) return;
                _dailyHoursAxis = value;
                RebuildDailyChartFields();
                _ = LocalStorage.SetItemAsync(DailyHoursAxisStorageKey, value.ToString());
                StateHasChanged();
            }
        }

        private ChartValueMode _dailyHoursValueMode = ChartValueMode.Percent;
        private ChartValueMode dailyHoursValueMode
        {
            get => _dailyHoursValueMode;
            set
            {
                if (_dailyHoursValueMode == value) return;
                _dailyHoursValueMode = value;
                RebuildDailyChartFields();
                _ = LocalStorage.SetItemAsync(DailyHoursValueModeStorageKey, value.ToString());
                StateHasChanged();
            }
        }

        private string DailyHoursAxisLabel => ChartPivotRules.AxisLabel(dailyHoursAxis);

        /// <summary>
        /// Recomputes the two chart-data fields fed by rawProjectData/filteredTasks. Reports
        /// can carry 40k+ rows, and these used to be live `=>` properties — MudChart binds
        /// Series/Labels/Options as separate parameters, so each one re-ran the full pivot
        /// (or, for Daily, BuildDailyStackedData's O(filteredTasks) scan) on every render,
        /// 3-4x over. Cache in fields instead, rebuilt only when the data or axis/mode
        /// actually changes — same convention as Management.razor.cs's filteredTasks/
        /// userSummaries fields.
        /// </summary>
        private void RebuildProjectMixChartFields()
        {
            (pivotedProjectChartData, projectMixPalette) = ComputeProjectMixChartFields(rawProjectData, projectMixAxis);
        }

        private (List<ProjectDataItem> Pivoted, string[]? Palette) ComputeProjectMixChartFields(
            List<ProjectDataItem> rawData, ChartAxis axis)
        {
            var pivoted = ChartPivotRules.Pivot(rawData, axis);
            var palette = ChartPivotRules.Palette(pivoted, axis, SettingsService.ProjectColorSource);
            return (pivoted, palette);
        }

        private void RebuildDailyChartFields()
        {
            var (series, labels, options) = ComputeDailyChartFields(filteredTasks, rawProjectData);
            dailySeries = series;
            dailyLabels = labels;
            dailyChartOptions = options;
        }

        private (List<ChartSeries<double>> Series, string[] Labels, ChartOptions Options) ComputeDailyChartFields(
            List<TrackedTask> tasks, List<ProjectDataItem> rawData)
        {
            var (series, labels, palette) = BuildDailyStackedData(tasks, rawData);
            var options = palette is { Length: > 0 } ? new ChartOptions { ChartPalette = palette } : new ChartOptions();
            return (series, labels, options);
        }

        /// <summary>
        /// Stacked-bar data for the Daily Hours chart: one series per category on the
        /// selected axis, one value per day (last 14 days with data). Percent mode stacks
        /// each day to 100% of that day's total; Duration mode stacks actual hours. Takes
        /// its task/raw-data lists as parameters (rather than reading the filteredTasks/
        /// rawProjectData fields) so a cancellable load can compute this into locals and
        /// commit fields atomically, without touching fields mid-computation.
        /// </summary>
        private (List<ChartSeries<double>> Series, string[] Labels, string[]? Palette) BuildDailyStackedData(
            List<TrackedTask> tasks, List<ProjectDataItem> rawData)
        {
            var days = tasks
                .GroupBy(t => t.UserDate)
                .OrderBy(g => g.Key)
                .Select(g => g.Key)
                .TakeLast(14)
                .ToList();

            if (days.Count == 0)
                return (new List<ChartSeries<double>>(), Array.Empty<string>(), null);

            var dayIndex = new Dictionary<DateTime, int>();
            for (int i = 0; i < days.Count; i++)
                dayIndex[days[i]] = i;

            // key -> (display name, per-day seconds)
            var categories = new Dictionary<string, (string Name, double[] Seconds)>();
            var categoryOrder = new List<string>();

            foreach (var task in tasks)
            {
                var taskDate = task.UserDate;
                if (!dayIndex.TryGetValue(taskDate, out var idx)) continue;

                var (key, name) = ChartPivotRules.CategoryKey(
                    task.Project?.ProjectId, task.Project?.Name,
                    task.Project?.OrganizationId, task.Project?.OrganizationName,
                    task.Project?.ProjectGroupId, task.Project?.ProjectGroupName,
                    dailyHoursAxis);

                if (!categories.TryGetValue(key, out var entry))
                {
                    entry = (name, new double[days.Count]);
                    categories[key] = entry;
                    categoryOrder.Add(key);
                }

                entry.Seconds[idx] += task.Duration.TotalSeconds;
            }

            // Stable order: biggest category first, so the stack and its legend read
            // consistently with the "Time by Project" doughnut above it.
            var orderedKeys = categoryOrder
                .OrderByDescending(k => categories[k].Seconds.Sum())
                .ToList();

            // Reuse the same Pivot+Palette used for the doughnut so a category (e.g. an
            // organization) gets the same color in both charts on this page.
            var pivoted = ChartPivotRules.Pivot(rawData, dailyHoursAxis);
            var pivotPalette = ChartPivotRules.Palette(pivoted, dailyHoursAxis, SettingsService.ProjectColorSource);
            var colorByKey = new Dictionary<string, string>();
            if (pivotPalette != null)
            {
                for (int i = 0; i < pivoted.Count && i < pivotPalette.Length; i++)
                    colorByKey[pivoted[i].ProjectId] = pivotPalette[i];
            }

            double[] dayTotals = new double[days.Count];
            foreach (var key in orderedKeys)
            {
                var seconds = categories[key].Seconds;
                for (int i = 0; i < days.Count; i++)
                    dayTotals[i] += seconds[i];
            }

            var series = new List<ChartSeries<double>>();
            var palette = new List<string>();
            foreach (var key in orderedKeys)
            {
                var (name, seconds) = categories[key];
                double[] values = dailyHoursValueMode == ChartValueMode.Duration
                    ? seconds.Select(s => s / 3600.0).ToArray()
                    : seconds.Select((s, i) => dayTotals[i] > 0 ? s / dayTotals[i] * 100.0 : 0.0).ToArray();

                series.Add(new ChartSeries<double> { Name = name, Data = values });
                palette.Add(colorByKey.TryGetValue(key, out var color) ? color : ProjectColorRules.FallbackGray);
            }

            var labels = days.Select(d => d.ToString("MM/dd")).ToArray();
            return (series, labels, palette.ToArray());
        }


        HttpClient client = null!;

        [CascadingParameter]
        private Task<AuthenticationState> AuthenticationStateTask { get; set; } = null!;

        [CascadingParameter(Name = "SetPageTitle")]
        private Action<string>? SetPageTitle { get; set; }

        #region Dependency Injection

        [Inject]
        protected NavigationManager Navigation { get; set; } = null!;

        [Inject]
        private IHttpClientFactory ClientFactory { get; set; } = null!;

        [Inject]
        private ISnackbar Snackbar { get; set; } = null!;

        [Inject]
        private UserSettingsService SettingsService { get; set; } = null!;

        [Inject]
        private ProjectsCache ProjectsCache { get; set; } = null!;

        [Inject]
        private TrackedTasksClient TrackedTasksClient { get; set; } = null!;

        [Inject]
        private AppSettingsCache AppSettingsCache { get; set; } = null!;

        [Inject]
        private IJSRuntime JS { get; set; } = null!;

        [Inject]
        private LocalStorageService LocalStorage { get; set; } = null!;

        #endregion

        protected override async Task OnInitializedAsync()
        {
            var authState = await AuthenticationStateTask;
            var user = authState.User;

            if (user.Identity != null && !user.Identity.IsAuthenticated)
                Navigation.NavigateTo($"{Navigation.BaseUri}auth/login", true);

            currentUserId = user.FindFirst(Constants.Claims.AppUserId)?.Value ?? string.Empty;

            client = ClientFactory.CreateClient(Constants.API.ClientName);

            SetPageTitle?.Invoke("Reports");

            await SettingsService.GetSettingsAsync();
            await LoadDisplayModeFromAppSettingsAsync();

            try
            {
                var savedTab = await LocalStorage.GetItemAsync<int?>(ActiveTabStorageKey);
                if (savedTab is SummaryTabIndex or DetailsTabIndex)
                    activeReportTab = savedTab.Value;
            }
            catch { /* default to Summary */ }

            // Restore the axis/value-mode the user last picked for each chart (default:
            // Organization / Percent), same pattern as the Dashboard's Project mix card.
            try
            {
                var savedProjectMixAxis = await LocalStorage.GetItemAsync<string>(ProjectMixAxisStorageKey);
                if (!string.IsNullOrEmpty(savedProjectMixAxis) && Enum.TryParse<ChartAxis>(savedProjectMixAxis, out var parsedProjectMixAxis))
                    _projectMixAxis = parsedProjectMixAxis;

                var savedProjectMixValueMode = await LocalStorage.GetItemAsync<string>(ProjectMixValueModeStorageKey);
                if (!string.IsNullOrEmpty(savedProjectMixValueMode) && Enum.TryParse<ChartValueMode>(savedProjectMixValueMode, out var parsedProjectMixValueMode))
                    _projectMixValueMode = parsedProjectMixValueMode;

                var savedDailyHoursAxis = await LocalStorage.GetItemAsync<string>(DailyHoursAxisStorageKey);
                if (!string.IsNullOrEmpty(savedDailyHoursAxis) && Enum.TryParse<ChartAxis>(savedDailyHoursAxis, out var parsedDailyHoursAxis))
                    _dailyHoursAxis = parsedDailyHoursAxis;

                var savedDailyHoursValueMode = await LocalStorage.GetItemAsync<string>(DailyHoursValueModeStorageKey);
                if (!string.IsNullOrEmpty(savedDailyHoursValueMode) && Enum.TryParse<ChartValueMode>(savedDailyHoursValueMode, out var parsedDailyHoursValueMode))
                    _dailyHoursValueMode = parsedDailyHoursValueMode;
            }
            catch { /* default to Organization / Percent */ }

            // Default to current month in the user's timezone
            var userToday = SettingsService.GetUserToday();
            dateFrom = new DateTime(userToday.Year, userToday.Month, 1);
            dateTo = userToday.ToDateTime(TimeOnly.MinValue);

            await LoadEmployeeOptionsAsync();
            loadCts?.Cancel();
            loadCts?.Dispose();
            var cts = new CancellationTokenSource();
            loadCts = cts;
            var ct = cts.Token; // capture once — a later `cts.Token` read can throw
                                 // ObjectDisposedException if a newer ApplyFilters/Init call
                                 // has already disposed this source by then.
            await Task.WhenAll(LoadProjects(), LoadAllTasks(ct));
            try
            {
                await ApplyClientFiltersAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // Cancelled while crunching the just-fetched data — leave the grid/charts
                // showing whatever was there before this load started.
            }
            isLoading = false;
        }

        private IEnumerable<UserOption> FilteredEmployeeOptions =>
            string.IsNullOrWhiteSpace(employeeSearchText)
                ? userOptions
                : userOptions.Where(u =>
                    u.UserName.Contains(employeeSearchText, StringComparison.OrdinalIgnoreCase));

        private string EmployeeSelectionLabel
        {
            get
            {
                if (selectedUserIds.Count == 0)
                    return "No employees selected";
                if (userOptions.Count > 0 && userOptions.All(u => selectedUserIds.Contains(u.UserId)))
                    return "All employees";
                var nameById = userOptions.ToDictionary(u => u.UserId, u => u.UserName);
                return string.Join(", ", selectedUserIds
                    .Select(id => nameById.GetValueOrDefault(id, id))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
            }
        }

        private async Task LoadEmployeeOptionsAsync()
        {
            try
            {
                var employees = await client.GetFromJsonAsync<List<ManageableEmployeeDto>>(
                    Constants.API.Analytics.GetManageableEmployees);
                userOptions = (employees ?? new())
                    .Select(e => new UserOption { UserId = e.UserId, UserName = e.UserName })
                    .OrderBy(u => u.UserName)
                    .ToList();
                canViewTeamReports = userOptions.Count > 0;
                if (canViewTeamReports)
                {
                    if (!string.IsNullOrEmpty(currentUserId)
                        && userOptions.Any(u => u.UserId == currentUserId))
                        selectedUserIds = new HashSet<string> { currentUserId };
                    else
                        selectedUserIds = new HashSet<string> { userOptions[0].UserId };
                    SyncEmployeeSelectionState();
                }
            }
            catch
            {
                // User:Tyme with the setting off used to 403; the API now returns [].
                // Any failure keeps Reports self-only.
                canViewTeamReports = false;
                userOptions = new();
            }
        }

        private void SyncEmployeeSelectionState()
        {
            if (userOptions.Count > 0 && userOptions.All(u => selectedUserIds.Contains(u.UserId)))
            {
                selectAllEmployeesChecked = true;
                selectNoneEmployeesChecked = false;
            }
            else if (selectedUserIds.Count == 0)
            {
                selectNoneEmployeesChecked = true;
                selectAllEmployeesChecked = false;
            }
            else
            {
                selectAllEmployeesChecked = false;
                selectNoneEmployeesChecked = false;
            }
        }

        private void OnSelectAllEmployeesChanged(bool value)
        {
            selectAllEmployeesChecked = value;
            if (value)
            {
                selectNoneEmployeesChecked = false;
                selectedUserIds = userOptions.Select(u => u.UserId).ToHashSet();
            }
            SyncEmployeeSelectionState();
        }

        private void OnSelectNoneEmployeesChanged(bool value)
        {
            selectNoneEmployeesChecked = value;
            if (value)
            {
                selectAllEmployeesChecked = false;
                selectedUserIds = new HashSet<string>();
            }
            SyncEmployeeSelectionState();
        }

        private void OnEmployeeCheckboxChanged(string userId, bool isChecked)
        {
            if (isChecked)
                selectedUserIds.Add(userId);
            else
                selectedUserIds.Remove(userId);
            SyncEmployeeSelectionState();
        }

        private sealed class UserOption
        {
            public string UserId { get; set; } = null!;
            public string UserName { get; set; } = null!;
        }

        /// <summary>Workspace mode from App Settings only — no per-user override.</summary>
        private async Task LoadDisplayModeFromAppSettingsAsync()
        {
            displayMode = EmployeeTimeDisplayMode.Both;
            try
            {
                var settings = await AppSettingsCache.GetAsync();
                displayMode = EmployeeTimeDisplayModeRules.FromAppSettings(
                    settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)));
            }
            catch
            {
                displayMode = EmployeeTimeDisplayMode.Both;
            }
        }

        private async Task LoadProjects()
        {
            // Used only for empty-search suggestions (first page of active projects).
            // Typed search hits the server via SearchProjects so projects past page 1 still appear.
            try
            {
                projects = (await ProjectsCache.LookupActiveAsync()).ToList();
            }
            catch (Exception ex)
            {
                Snackbar.AddApiError(ex, "Couldn't load projects.");
            }
        }

        private async Task LoadAllTasks(CancellationToken ct)
        {
            loadedPageCount = 0;
            loadedRowCount = 0;
            loadedTotalCount = 0;
            try
            {
                if (canViewTeamReports)
                {
                    allTasks = await LoadTeamReportTasksAsync(ct);
                    return;
                }

                allTasks = await TrackedTasksClient.LoadRangeAsync(dateFrom, dateTo);
            }
            catch (OperationCanceledException)
            {
                // User cancelled - keep showing the previous result, if any.
            }
            catch (Exception ex)
            {
                Snackbar.AddApiError(ex, "Couldn't load tracked tasks.");
            }
        }

        private async Task<List<TrackedTask>> LoadTeamReportTasksAsync(CancellationToken ct)
        {
            if (selectedUserIds.Count == 0)
                return new List<TrackedTask>();

            var dtos = await LoadAllTeamReportPagesAsync(ct);
            try
            {
                await SettingsService.GetSettingsAsync();
            }
            catch
            {
                // Tests / offline: fall back to UTC.
            }

            var tz = SettingsService.GetTimeZoneInfo();
            return dtos.Select(d => new TrackedTask(d, tz)).ToList();
        }

        /// <summary>
        /// Pages GetTeamReports to completion ("all employees" + a wide date range).
        /// Correctness over speed: the full result must come back untruncated, so this loops
        /// across HTTP requests (server returns one bounded page per call) instead of either
        /// downloading everything in one request or stopping early. Mirrors the
        /// HasNext-driven loop in ProjectsCache.LookupActiveAsync. Caller must not build the
        /// report from a partial result — only use the return value once this completes.
        /// </summary>
        private async Task<List<TrackedTaskDto>> LoadAllTeamReportPagesAsync(CancellationToken ct)
        {
            // Fetch the total up front (its own fast COUNT, no includes) so the progress
            // text has something to show immediately instead of only updating once the
            // first full page — which can itself take a while — comes back.
            try
            {
                var countUrl = Constants.API.Analytics.ConstructUrlForTeamReportsCount(
                    dateFrom, dateTo, selectedUserIds, selectedProject?.ProjectId);
                var count = await client.GetFromJsonAsync<TeamReportsCountDto>(countUrl, ct);
                loadedTotalCount = count?.TotalCount ?? 0;
                RefreshLoadProgress();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Purely informational — if the count call fails, paging still works.
            }

            var all = new List<TrackedTaskDto>();
            var pageNumber = 1;
            const int maxPages = 200;

            while (pageNumber <= maxPages)
            {
                ct.ThrowIfCancellationRequested();

                var url = Constants.API.Analytics.ConstructUrlForTeamReports(
                    dateFrom, dateTo, selectedUserIds, selectedProject?.ProjectId, pageNumber);
                var page = await client.GetFromJsonAsync<PagedResponse<TrackedTaskDto>>(url, ct);
                if (page?.Items == null)
                    break;

                all.AddRange(page.Items);
                loadedPageCount = pageNumber;
                loadedRowCount = all.Count;
                RefreshLoadProgress();

                if (!page.HasNext)
                    break;

                pageNumber++;
            }

            return all;
        }

        private void RefreshLoadProgress()
        {
            try
            {
                StateHasChanged();
            }
            catch (InvalidOperationException)
            {
                // Render handle not assigned — only happens when this method is invoked
                // directly via reflection in tests, not in the real app.
            }
        }

        private async Task ApplyFilters()
        {
            loadCts?.Cancel();
            loadCts?.Dispose();
            var cts = new CancellationTokenSource();
            loadCts = cts;
            var ct = cts.Token; // capture once — see OnInitializedAsync for why

            isLoading = true;
            await LoadAllTasks(ct);
            try
            {
                await ApplyClientFiltersAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // Cancelled while crunching the just-fetched data — leave the grid/charts
                // showing whatever was there before this load started.
            }
            isLoading = false;
            StateHasChanged();
        }

        private void CancelLoad()
        {
            loadCts?.Cancel();
        }

        /// <summary>
        /// Several full passes over a potentially huge (40k+) row set — cheap individually,
        /// but on Blazor WASM's single UI thread a long synchronous run blocks the renderer,
        /// so Cancel can't even be clicked until it's done. Yielding between stages hands
        /// control back to the browser so a pending Cancel click gets processed and this
        /// bails out via ct.ThrowIfCancellationRequested() instead of running to completion.
        /// Every stage computes into a local — nothing is written to a page field until
        /// every stage has finished without cancelling, and then everything is committed in
        /// one block. Without this, a cancellation partway through could leave filteredTasks
        /// reflecting the new filter while taskDetailRows/summary/charts still showed the
        /// previous one — a visibly inconsistent report with no indication anything was cut
        /// short, instead of "showing whatever was there before this load started" as
        /// intended.
        /// </summary>
        private async Task ApplyClientFiltersAsync(CancellationToken ct)
        {
            var newFilteredTasks = allTasks.Where(t =>
            {
                var taskDate = t.UserDate;
                if (dateFrom.HasValue && taskDate < dateFrom.Value.Date) return false;
                if (dateTo.HasValue && taskDate > dateTo.Value.Date) return false;
                if (selectedProject != null && t.ProjectId != selectedProject.ProjectId) return false;
                return true;
            }).OrderByDescending(t => t.StartDate).ToList();

            ct.ThrowIfCancellationRequested();
            await Task.Yield();

            var newTaskDetailRows = BuildTaskDetailRows(newFilteredTasks)
                .Where(RowDateInFilter)
                .ToList();

            ct.ThrowIfCancellationRequested();
            await Task.Yield();

            var summary = ComputeSummary(newFilteredTasks, newTaskDetailRows);

            ct.ThrowIfCancellationRequested();
            await Task.Yield();

            var newRawProjectData = ComputeRawProjectData(newFilteredTasks);
            var (newPivoted, newPalette) = ComputeProjectMixChartFields(newRawProjectData, projectMixAxis);
            var (newDailySeries, newDailyLabels, newDailyOptions) = ComputeDailyChartFields(newFilteredTasks, newRawProjectData);

            // Nothing past this point can throw OperationCanceledException — commit atomically.
            filteredTasks = newFilteredTasks;
            taskDetailRows = newTaskDetailRows;
            totalTimeFormatted = summary.TotalTimeFormatted;
            topProjectName = summary.TopProjectName;
            avgPerDayFormatted = summary.AvgPerDayFormatted;
            durationTotalFormatted = summary.DurationTotalFormatted;
            rawProjectData = newRawProjectData;
            pivotedProjectChartData = newPivoted;
            projectMixPalette = newPalette;
            dailySeries = newDailySeries;
            dailyLabels = newDailyLabels;
            dailyChartOptions = newDailyOptions;
        }

        private bool RowDateInFilter(TrackedTask row)
        {
            var taskDate = row.UserDate;
            if (dateFrom.HasValue && taskDate < dateFrom.Value.Date) return false;
            if (dateTo.HasValue && taskDate > dateTo.Value.Date) return false;
            return true;
        }

        private static string FormatReportDate(TrackedTask task) => task.UserDate.ToString("MM/dd/yyyy");

        private (string TotalTimeFormatted, string TopProjectName, string AvgPerDayFormatted, string DurationTotalFormatted)
            ComputeSummary(List<TrackedTask> tasksForSummary, List<TrackedTask> detailRowsForSummary)
        {
            var totalSeconds = tasksForSummary.Sum(t => t.Duration.TotalSeconds);
            var totalTimeFormatted = FormatTime(totalSeconds);

            // Top project
            var topProject = tasksForSummary
                .Where(t => t.Project != null)
                .GroupBy(t => t.Project!.Name)
                .OrderByDescending(g => g.Sum(t => t.Duration.TotalSeconds))
                .FirstOrDefault();
            var topProjectName = topProject?.Key ?? "None";

            // Average per day
            var distinctDays = tasksForSummary.Select(t => t.UserDate).Distinct().Count();
            var avgPerDayFormatted = distinctDays > 0
                ? FormatTime(totalSeconds / distinctDays)
                : "00:00";

            // Details-tab footer total.
            var durationTotalFormatted = WeekEntryGridRules.FormatDuration(TimeSpan.FromSeconds(
                detailRowsForSummary.Sum(t => t.Duration.TotalSeconds)));

            return (totalTimeFormatted, topProjectName, avgPerDayFormatted, durationTotalFormatted);
        }

        /// <summary>
        /// Flat per-project totals for the filtered range. Both the "Time by Project"
        /// doughnut and the Daily Hours breakdown re-pivot this via ChartPivotRules so
        /// Org/Project/Group grouping and coloring stay identical between the two charts
        /// (and match the Dashboard's equivalent card).
        /// </summary>
        private List<ProjectDataItem> ComputeRawProjectData(List<TrackedTask> tasksForProjectData)
        {
            return tasksForProjectData
                .GroupBy(t => t.Project?.ProjectId ?? "None")
                .Select(g =>
                {
                    var sample = g.First().Project;
                    return new ProjectDataItem(
                        sample?.ProjectId ?? "None",
                        sample?.Name ?? "None",
                        TimeSpan.FromSeconds(g.Sum(t => t.Duration.TotalSeconds)),
                        "")
                    {
                        OrganizationId = sample?.OrganizationId,
                        OrganizationName = sample?.OrganizationName,
                        OrganizationColor = sample?.OrganizationColor,
                        ProjectGroupId = sample?.ProjectGroupId,
                        ProjectGroupName = sample?.ProjectGroupName,
                        ProjectGroupColor = sample?.ProjectGroupColor
                    };
                })
                .ToList();
        }

        private async Task ClearFilters()
        {
            var userToday = SettingsService.GetUserToday();
            dateFrom = new DateTime(userToday.Year, userToday.Month, 1);
            dateTo = userToday.ToDateTime(TimeOnly.MinValue);
            selectedProject = null;
            if (canViewTeamReports)
            {
                if (!string.IsNullOrEmpty(currentUserId)
                    && userOptions.Any(u => u.UserId == currentUserId))
                    selectedUserIds = new HashSet<string> { currentUserId };
                else if (userOptions.Count > 0)
                    selectedUserIds = new HashSet<string> { userOptions[0].UserId };
                else
                    selectedUserIds = new HashSet<string>();
                SyncEmployeeSelectionState();
            }
            await ApplyFilters();
        }

        private async Task<IEnumerable<Project>> SearchProjects(string? value, CancellationToken token)
        {
            // Must query the server — Lookup is capped at 25 rows. Filtering the
            // preloaded list made projects like "IT Support" invisible when they
            // fall outside the first page alphabetically.
            if (string.IsNullOrWhiteSpace(value))
                return projects;

            try
            {
                return await ProjectsCache.LookupActiveAsync(search: value);
            }
            catch (Exception ex)
            {
                Snackbar.AddApiError(ex, "Couldn't search projects.");
                return Enumerable.Empty<Project>();
            }
        }

        private List<TrackedTask> BuildTaskDetailRows(IEnumerable<TrackedTask> tasks)
        {
            var rows = new List<TrackedTask>();
            foreach (var task in tasks)
            {
                var hasAdj = task.ManagerAdjustment != null
                    && task.AdjustmentKind is "Alias" or "Direct";

                if (EmployeeTimeDisplayModeRules.IncludeOriginal(displayMode, hasAdj))
                    rows.Add(task);

                if (!EmployeeTimeDisplayModeRules.IncludeAdjustmentOverlay(displayMode, hasAdj)
                    || task.ManagerAdjustment == null)
                    continue;

                var adjustment = task.ManagerAdjustment;
                var isAlias = task.AdjustmentKind == "Alias";
                // adjustment.StartDate is always a UTC instant from the server (there's no
                // all-day concept for a manager adjustment) — but EF/JSON deserialization can
                // leave Kind as Unspecified rather than Utc. .ToUniversalTime() on an
                // Unspecified value reinterprets it through the machine's LOCAL timezone,
                // which is wrong here (same bug class fixed in TrackedTask's own
                // constructor) — SpecifyKind just relabels the already-correct UTC value.
                var startUtc = adjustment.StartDate.Kind == DateTimeKind.Utc
                    ? adjustment.StartDate
                    : DateTime.SpecifyKind(adjustment.StartDate, DateTimeKind.Utc);

                rows.Add(new TrackedTask
                {
                    TaskId = task.TaskId,
                    Details = adjustment.Details,
                    Duration = adjustment.Duration,
                    StartDate = startUtc,
                    UserDate = SettingsService.ConvertToUserTime(startUtc).Date,
                    EndDate = adjustment.Duration > TimeSpan.Zero
                        ? startUtc + adjustment.Duration
                        : null,
                    ProjectId = adjustment.ProjectId,
                    Project = string.IsNullOrEmpty(adjustment.ProjectId) && string.IsNullOrEmpty(adjustment.ProjectName)
                        ? null
                        : new Project
                        {
                            ProjectId = adjustment.ProjectId ?? string.Empty,
                            Name = adjustment.ProjectName ?? "None",
                            OrganizationName = adjustment.OrganizationName,
                            OrganizationColor = adjustment.OrganizationColor,
                            ProjectGroupName = adjustment.ProjectGroupName,
                            ProjectGroupColor = adjustment.ProjectGroupColor
                        },
                    IsMonthSubmitted = task.IsMonthSubmitted,
                    UserId = task.UserId,
                    UserName = task.UserName,
                    IsManagerAdjusted = !isAlias,
                    AdjustmentKind = isAlias ? "AliasOverlay" : "DirectOverlay"
                });
            }

            return rows;
        }

        private static string FormatTime(double totalSeconds)
        {
            var ts = TimeSpan.FromSeconds(totalSeconds);
            int hours = (ts.Days * 24) + ts.Hours;
            return $"{hours:00}:{ts.Minutes:00}";
        }

        private async Task OnActiveReportTabChanged(int index)
        {
            activeReportTab = index;
            // Commit the tab-switch itself (header highlight, panel visibility) as its own
            // render before anything else — otherwise whatever heavy work the now-visible
            // panel does (e.g. the Details grid's virtualization measuring itself after being
            // hidden) runs in the same synchronous pass as the click, so the tab appears to
            // hang instead of switching immediately and then catching up.
            StateHasChanged();
            await Task.Yield();
            try
            {
                await LocalStorage.SetItemAsync(ActiveTabStorageKey, activeReportTab);
            }
            catch { /* non-fatal — just won't be remembered next visit */ }
        }

        /// <summary>Exports the Details grid. The Download button only renders on that tab —
        /// Summary is charts/stats, not a row export.</summary>
        private async Task DownloadCsvAsync()
        {
            var sb = new StringBuilder();

            if (canViewTeamReports)
                sb.AppendLine("\"Date\",\"Employee\",\"Project\",\"Details\",\"Duration (hours)\"");
            else
                sb.AppendLine("\"Date\",\"Project\",\"Details\",\"Duration (hours)\"");
            foreach (var task in taskDetailRows)
            {
                var duration = DurationCsvRules.ToDecimalHours(task.Duration.TotalSeconds);
                var project = task.Project?.DisplayName ?? task.Project?.Name ?? "None";
                if (canViewTeamReports)
                {
                    sb.AppendLine(
                        $"\"{Escape(FormatReportDate(task))}\"," +
                        $"\"{Escape(task.UserName ?? "Unknown")}\"," +
                        $"\"{Escape(project)}\"," +
                        $"\"{Escape(task.Details)}\"," +
                        duration);
                }
                else
                {
                    sb.AppendLine(
                        $"\"{Escape(FormatReportDate(task))}\"," +
                        $"\"{Escape(project)}\"," +
                        $"\"{Escape(task.Details)}\"," +
                        duration);
                }
            }

            await TriggerCsvDownloadAsync(sb.ToString());
        }

        private async Task TriggerCsvDownloadAsync(string csv)
        {
            var bytes = Encoding.UTF8.GetBytes(csv);
            var base64 = Convert.ToBase64String(bytes);
            var fileName = $"Reports_{dateFrom:yyyyMMdd}_{dateTo:yyyyMMdd}.csv";

            await JS.InvokeVoidAsync("eval",
                $"var a=document.createElement('a');" +
                $"a.href='data:text/csv;base64,{base64}';" +
                $"a.download='{fileName}';" +
                $"document.body.appendChild(a);a.click();document.body.removeChild(a);");
        }

        private static string Escape(string? value) =>
            value?.Replace("\"", "\"\"") ?? "";
    }
}
