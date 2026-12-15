using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Shared.Constants;
using My.Shared.Dtos;
using My.Shared.Dtos.Analytics;
using My.Shared.Dtos.Dashboard;
using My.Shared.Dtos.Paging;
using My.Shared.Dtos.TrackedTask;
using My.Shared.Rules;
using My.DAL.Data;
using My.DAL.Models;
using My.DAL.Repository;
using My.Shared;

namespace My.Functions
{
    public class AnalyticsFunctions
    {
        private readonly IRepositoryFactory repositoryFactory;
        private readonly IRepository<TrackedTask> trackedTaskRepository;
        private readonly IRepository<TrackedTaskAlias> aliasRepository;
        private readonly IRepository<TimeSubmission> submissionRepository;
        private readonly ApplicationDbContext dbContext;
        private readonly AppMapper mapper;
        private readonly ILogger<AnalyticsFunctions> logger;

        public AnalyticsFunctions(
            IRepositoryFactory repositoryFactory,
            ApplicationDbContext dbContext,
            AppMapper mapper,
            ILogger<AnalyticsFunctions> logger)
        {
            this.logger = logger;
            this.dbContext = dbContext;
            this.mapper = mapper;
            this.repositoryFactory = repositoryFactory;
            trackedTaskRepository = repositoryFactory.GetRepository<TrackedTask>();
            aliasRepository = repositoryFactory.GetRepository<TrackedTaskAlias>();
            submissionRepository = repositoryFactory.GetRepository<TimeSubmission>();
        }

        /// <summary>
        /// Single endpoint that returns all dashboard data in one query.
        /// Loads only the last 12 months of tasks instead of the entire history.
        /// </summary>
        [Function("GetDashboard")]
        public async Task<IActionResult> GetDashboardAsync([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "analytics/dashboard")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            if (AuthGates.RequireScopedTyme(principal, out var userId) is IActionResult unauth) return unauth;

            // Load last 12 months of data in a single DB query
            var now = DateTime.UtcNow;
            var twelveMonthsAgo = new DateTime(now.Year, now.Month, 1).AddMonths(-11).ToUniversalTime();

            var tasks = await trackedTaskRepository.Get(
                x => x.UserId == userId && x.StartDate >= twelveMonthsAgo,
                includeProperties: "Project.Organization,Project.ProjectGroup,Project.Department");

            var taskList = tasks.ToList();
            var workdayRow = await dbContext.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == Constants.SettingKeys.WorkdayHours);
            var workdayHours = AllDayEntryRules.ParseWorkdayHours(workdayRow?.Value);
            TimeSpan HoursOf(TrackedTask t) => TeamAvailabilityHoursRules.HoursFor(
                t.Project?.CountsAsTime,
                t.IsAllDay, t.StartDate, t.EndDate, t.Duration, workdayHours);

            // This month / last month boundaries
            var thisMonthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var lastMonthStart = thisMonthStart.AddMonths(-1);

            var thisMonthTasks = taskList.Where(t => t.StartDate >= thisMonthStart).ToList();
            var lastMonthTasks = taskList.Where(t => t.StartDate >= lastMonthStart && t.StartDate < thisMonthStart).ToList();

            // Monthly bar chart (last 12 months)
            var monthlyChart = taskList
                .GroupBy(t => new { t.StartDate.Year, t.StartDate.Month })
                .OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
                .Select(g => new WorkTimePerMonthDto
                {
                    Time = new DateTime(g.Key.Year, g.Key.Month, 1).ToString("yyyy MMM"),
                    WorkTimeInSeconds = g.Sum(t => HoursOf(t).TotalSeconds)
                })
                .ToList();

            // Project doughnut chart (last 12 months) — enriched with parent IDs/names/colors
            // so the client can re-pivot by Organization or Project Group and color
            // segments by whichever axis is active without another round trip.
            var projectChart = taskList
                .GroupBy(t => new
                {
                    Id = t.ProjectId ?? "None",
                    Name = t.Project?.Name ?? "None",
                    OrgId = t.Project?.OrganizationId,
                    OrgName = t.Project?.Organization?.Name,
                    OrgColor = t.Project?.Organization?.Color,
                    GroupId = t.Project?.ProjectGroupId,
                    GroupName = t.Project?.ProjectGroup?.Name,
                    GroupColor = t.Project?.ProjectGroup?.Color
                })
                .Select(g => new ProjectDataItemDto
                {
                    ProjectId = g.Key.Id,
                    ProjectName = g.Key.Name,
                    Time = TimeSpan.FromSeconds(g.Sum(t => HoursOf(t).TotalSeconds)),
                    OrganizationId = g.Key.OrgId,
                    OrganizationName = g.Key.OrgName,
                    OrganizationColor = g.Key.OrgColor,
                    ProjectGroupId = g.Key.GroupId,
                    ProjectGroupName = g.Key.GroupName,
                    ProjectGroupColor = g.Key.GroupColor
                })
                .OrderByDescending(p => p.Time)
                .ToList();

            var dashboard = new DashboardDto
            {
                ThisMonth = BuildMonthSummary(thisMonthTasks, workdayHours),
                LastMonth = BuildMonthSummary(lastMonthTasks, workdayHours),
                MonthlyChart = monthlyChart,
                ProjectChart = projectChart
            };

            return new OkObjectResult(dashboard);
        }

        private AmountOfWorkTimeDto BuildMonthSummary(List<TrackedTask> tasks, double workdayHours)
        {
            double totalSeconds = tasks.Sum(t => TeamAvailabilityHoursRules.HoursFor(
                t.Project?.CountsAsTime, t.IsAllDay, t.StartDate, t.EndDate, t.Duration, workdayHours).TotalSeconds);
            var (topName, topSeconds) = FindTopProject(tasks, workdayHours);

            return new AmountOfWorkTimeDto
            {
                AmountWorkTime = totalSeconds,
                AmountWorkTimeText = GetAmountWorkTimeFormatted(totalSeconds),
                TopProject = topName,
                TopProjectAmounTime = topSeconds,
                TopProjectAmounTimeText = GetAmountWorkTimeFormatted(topSeconds)
            };
        }

        /// <summary>
        /// Employee-picker source for Management, Data Extraction, and Reports team view.
        /// Manager:Tyme+ always receive the list. Other Tyme users receive it only when
        /// <see cref="Constants.SettingKeys.TymeAllowUserTeamReports"/> is on; otherwise
        /// an empty array (200, not 403 — Reports probes this without a permission snackbar).
        /// </summary>
        [Function("GetManageableEmployees")]
        public async Task<IActionResult> GetManageableEmployeesAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "analytics/manageableemployees")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            if (AuthGates.RequireScopedTyme(principal) is IActionResult unauth)
                return unauth;

            if (!await CallerCanViewTymeTeamReportsAsync(principal))
                return new OkObjectResult(Array.Empty<ManageableEmployeeDto>());

            var users = await dbContext.ApplicationUsers
                .Where(u => u.IsActive && !u.IsArchived)
                .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email })
                .ToListAsync();

            if (users.Count == 0)
                return new OkObjectResult(Array.Empty<ManageableEmployeeDto>());

            var userIds = users.Select(u => u.Id).ToList();
            var roleRows = await (from ur in dbContext.UserRoles
                                  where userIds.Contains(ur.UserId)
                                  join r in dbContext.Roles on ur.RoleId equals r.Id
                                  select new { ur.UserId, RoleName = r.Name! })
                                 .ToListAsync();
            var rolesByUser = roleRows
                .GroupBy(x => x.UserId)
                .ToDictionary(g => g.Key, g => (IList<string>)g.Select(x => x.RoleName).ToList());

            var result = new List<ManageableEmployeeDto>(users.Count);
            foreach (var user in users)
            {
                var roles = rolesByUser.TryGetValue(user.Id, out var rs) ? rs : Array.Empty<string>();
                if (!Constants.Roles.IsVisibleInTymeTeamView(principal, roles)) continue;

                result.Add(new ManageableEmployeeDto
                {
                    UserId = user.Id,
                    UserName = UserDisplayNameRules.Resolve(user.FirstName, user.LastName, user.Email)
                });
            }

            return new OkObjectResult(result.OrderBy(u => u.UserName).ToList());
        }

        /// <summary>
        /// Manager:Tyme entity-centric table extract — requested datasets only, with optional scope filters.
        /// </summary>
        [Function("GetTymeDataExtraction")]
        public async Task<IActionResult> GetTymeDataExtractionAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "analytics/dataextraction")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            if (AuthGates.RequireScopedTyme(principal, Constants.Roles.Manager) is IActionResult unauth)
                return unauth;

            if (!TymeDataExtractionRules.TryParseEntities(req.Query["Entities"], out var entities, out var parseError))
                return new BadRequestObjectResult(parseError);

            DateTime? from = DateTime.TryParse(req.Query["From"], out var f) ? f.ToUniversalTime() : null;
            DateTime? to = DateTime.TryParse(req.Query["To"], out var t) ? t.ToUniversalTime().AddDays(1).AddTicks(-1) : null;

            if (TymeDataExtractionRules.ValidateRequest(entities, from, to) is { } validationError)
                return new BadRequestObjectResult(validationError);

            var includeArchived = bool.TryParse(req.Query["IncludeArchived"], out var archived) && archived;
            var organizationId = string.IsNullOrWhiteSpace(req.Query["OrganizationId"]) ? null : req.Query["OrganizationId"];
            var projectGroupId = string.IsNullOrWhiteSpace(req.Query["ProjectGroupId"]) ? null : req.Query["ProjectGroupId"];
            var projectId = string.IsNullOrWhiteSpace(req.Query["ProjectId"]) ? null : req.Query["ProjectId"];

            var userIds = new HashSet<string>(StringComparer.Ordinal);
            var rawUserIds = req.Query["UserIds"];
            if (!string.IsNullOrWhiteSpace(rawUserIds))
            {
                foreach (var id in rawUserIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    userIds.Add(id);
            }

            var builder = new Helpers.TymeDataExtractionBuilder(dbContext, repositoryFactory);
            var export = await builder.BuildAsync(new Helpers.TymeDataExtractionRequest
            {
                Entities = entities,
                FromUtc = from,
                ToUtc = to,
                IncludeArchived = includeArchived,
                OrganizationId = organizationId,
                ProjectGroupId = projectGroupId,
                ProjectId = projectId,
                UserIds = userIds
            });

            return new OkObjectResult(export);
        }

        /// <summary>
        /// Row count for the same filter as GetTeamReports, with no includes/mapping — lets
        /// the client show a total up front instead of waiting for page data to know how
        /// much there is (progress UI). Called once, before paging starts.
        /// </summary>
        [Function("GetTeamReportsCount")]
        public async Task<IActionResult> GetTeamReportsCountAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "analytics/teamreports/count")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            if (AuthGates.RequireScopedTyme(principal, out var userId) is IActionResult unauth)
                return unauth;

            if (!await CallerCanViewTymeTeamReportsAsync(principal))
                return new StatusCodeResult(403);

            var filter = await ResolveTeamReportsFilterAsync(req, principal, userId);
            if (filter.UserIds.Count == 0)
                return new OkObjectResult(new TeamReportsCountDto { TotalCount = 0 });

            var totalCount = await TrackedTaskRangeQuery.CountForUsersAsync(
                dbContext, filter.UserIds, filter.From, filter.To, filter.ProjectId);
            return new OkObjectResult(new TeamReportsCountDto { TotalCount = totalCount });
        }

        /// <summary>
        /// Shared by GetTeamReportsAsync/GetTeamReportsCountAsync: parses From/To/ProjectId
        /// and intersects the requested UserIds with what the caller may actually see.
        /// Factored out so the two endpoints' visibility rules can never silently drift —
        /// the displayed total and the paged rows it describes must always agree on who's
        /// included. Each caller still runs its own auth gate (401/403) before this.
        /// </summary>
        private async Task<(HashSet<string> UserIds, DateTime? From, DateTime? To, string? ProjectId)>
            ResolveTeamReportsFilterAsync(HttpRequestData req, ClaimsPrincipal principal, string callerUserId)
        {
            DateTime? from = DateTime.TryParse(req.Query["From"], out var f) ? f.ToUniversalTime() : null;
            DateTime? to = DateTime.TryParse(req.Query["To"], out var t) ? t.ToUniversalTime().AddDays(1).AddTicks(-1) : null;

            var requestedIds = ParseUserIds(req.Query["UserIds"]);
            if (requestedIds.Count == 0)
                requestedIds.Add(callerUserId);

            var visible = await ListVisibleTymeUserIdsAsync(principal);
            visible.Add(callerUserId);
            requestedIds.IntersectWith(visible);

            var projectId = req.Query["ProjectId"];
            return (requestedIds, from, to, string.IsNullOrWhiteSpace(projectId) ? null : projectId);
        }

        /// <summary>
        /// Read-only other-users' tasks for Reports. SQL-filters by the requested user ids
        /// (intersected with Tyme team visibility). Empty UserIds returns the caller's rows only.
        /// Does not reuse alluserstasks (that loads every task in the window for corrections).
        /// </summary>
        [Function("GetTeamReports")]
        public async Task<IActionResult> GetTeamReportsAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "analytics/teamreports")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            if (AuthGates.RequireScopedTyme(principal, out var userId) is IActionResult unauth)
                return unauth;

            if (!await CallerCanViewTymeTeamReportsAsync(principal))
                return new StatusCodeResult(403);

            var filter = await ResolveTeamReportsFilterAsync(req, principal, userId);
            if (filter.UserIds.Count == 0)
                return new OkObjectResult(EmptyTeamReportsPage());

            var pageNumber = int.TryParse(req.Query["PageNumber"], out var pn) && pn > 0 ? pn : 1;

            var tasks = await TrackedTaskRangeQuery.LoadForUsersAsync(
                dbContext, filter.UserIds, filter.From, filter.To, filter.ProjectId, pageNumber);
            if (tasks.Count == 0)
                return new OkObjectResult(EmptyTeamReportsPage());

            var workdayHours = await GetWorkdayHoursAsync();
            var taskUserIds = tasks.Select(x => x.UserId).Distinct().ToList();
            var submittedRows = await dbContext.TimeSubmissions.AsNoTracking()
                .Where(s => taskUserIds.Contains(s.UserId))
                .Select(s => new { s.UserId, s.Year, s.Month })
                .ToListAsync();
            var submittedSet = submittedRows
                .Select(s => (s.UserId, s.Year, s.Month))
                .ToHashSet();

            var dtos = tasks.Select(task =>
            {
                var dto = mapper.TrackedTaskToDto(task);
                dto.Details ??= string.Empty;
                dto.Duration = TeamAvailabilityHoursRules.DisplayDuration(
                    task.Project?.CountsAsTime,
                    task.IsAllDay, task.StartDate, task.EndDate, task.Duration, workdayHours);
                dto.IsMonthSubmitted = submittedSet.Contains((task.UserId, task.StartDate.Year, task.StartDate.Month));
                dto.User = ToUserDto(task.User);
                return dto;
            }).ToList();

            var taskIds = tasks.Select(t => t.TaskId).ToList();
            var adjustmentContext = await TrackedTaskAdjustmentEnricher.LoadForTasksAsync(dbContext, taskIds);
            for (var i = 0; i < dtos.Count; i++)
            {
                adjustmentContext.Aliases.TryGetValue(tasks[i].TaskId, out var alias);
                adjustmentContext.Audits.TryGetValue(tasks[i].TaskId, out var audit);
                TrackedTaskAdjustmentEnricher.ApplyEmployeeView(
                    dtos[i], alias, audit, adjustmentContext, mapper, workdayHours);
            }

            // HasNext is approximated from page fullness (no separate COUNT query over a
            // potentially huge table) — a false positive only costs the client one extra,
            // empty follow-up page. Applies whether or not a project filter is set, but only
            // when the request is actually bounded/paged: the unbounded branch (From/To both
            // absent) ignores PageNumber and always returns its own single capped batch, so
            // claiming HasNext there would make the client re-request and receive the exact
            // same rows again, looping until its own retry cap.
            var isBoundedPaged = filter.From.HasValue && filter.To.HasValue;
            var hasNext = isBoundedPaged && dtos.Count == Constants.API.Analytics.TeamReportsPageSize;
            return new OkObjectResult(new PagedResponse<TrackedTaskDto>
            {
                Items = dtos,
                PageSize = Constants.API.Analytics.TeamReportsPageSize,
                CurrentPage = pageNumber,
                HasNext = hasNext
            });
        }

        private static PagedResponse<TrackedTaskDto> EmptyTeamReportsPage() => new()
        {
            Items = Array.Empty<TrackedTaskDto>(),
            PageSize = Constants.API.Analytics.TeamReportsPageSize,
            CurrentPage = 1,
            HasNext = false
        };

        [Function("GetAllUsersTrackedTasks")]
        public async Task<IActionResult> GetAllUsersTrackedTasksAsync([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "analytics/alluserstasks")] HttpRequestData req)
        {
            var principal = new ClaimsPrincipal(req.Identities);
            if (AuthGates.RequireScopedTyme(principal, out var userId, Constants.Roles.Manager) is IActionResult unauth) return unauth;

            DateTime? from = DateTime.TryParse(req.Query["From"], out var f) ? f.ToUniversalTime() : null;
            DateTime? to = DateTime.TryParse(req.Query["To"], out var t) ? t.ToUniversalTime().AddDays(1).AddTicks(-1) : null;

            var tasks = (await trackedTaskRepository.Get(
                filter: task =>
                    (from == null || task.StartDate >= from) &&
                    (to == null || task.StartDate <= to) &&
                    (task.Project == null || task.Project.CountsAsTime),
                includeProperties: "Project.Organization,Project.ProjectGroup,User")).ToList();

            // Overlay manager-created aliases on top of the originals.
            var taskIds = tasks.Select(t => t.TaskId).ToList();
            var aliases = (await aliasRepository.Get(
                a => taskIds.Contains(a.TaskId),
                includeProperties: "Project.Organization,Project.ProjectGroup")).ToList();
            var aliasByTaskId = aliases.ToDictionary(a => a.TaskId);

            var audits = await dbContext.TrackedTaskCorrectionAudits.AsNoTracking()
                .Where(a => taskIds.Contains(a.TaskId))
                .ToListAsync();
            var auditByTaskId = audits.ToDictionary(a => a.TaskId);
            var prevProjectIds = audits
                .Where(a => !string.IsNullOrEmpty(a.PreviousProjectId))
                .Select(a => a.PreviousProjectId!)
                .Distinct()
                .ToList();
            var prevProjectsById = prevProjectIds.Count == 0
                ? new Dictionary<string, Project>()
                : await dbContext.Projects.AsNoTracking()
                    .Include(p => p.Organization)
                    .Include(p => p.ProjectGroup)
                    .Where(p => prevProjectIds.Contains(p.ProjectId))
                    .ToDictionaryAsync(p => p.ProjectId);

            // Submission lookup to mark each row as IsMonthSubmitted (controls who can edit).
            var userIds = tasks.Select(x => x.UserId).Distinct().ToList();
            var submissions = (await submissionRepository.Get(
                s => userIds.Contains(s.UserId))).ToList();
            var submittedSet = submissions
                .Select(s => (s.UserId, s.Year, s.Month))
                .ToHashSet();

            var rolesByUser = await LoadRolesByUserAsync(userIds);

            var workdayRow = await dbContext.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == Constants.SettingKeys.WorkdayHours);
            var workdayHours = AllDayEntryRules.ParseWorkdayHours(workdayRow?.Value);
            // task.Duration is 0 for all-day entries of 24h+ (SQL time cannot store that) —
            // always read the real value through EffectiveDuration, never the raw column.
            TimeSpan ActualDuration(TrackedTask t) => TeamAvailabilityHoursRules.HoursFor(
                t.Project?.CountsAsTime, t.IsAllDay, t.StartDate, t.EndDate, t.Duration, workdayHours);
            // Same idea for a Direct-correction audit's "previous" snapshot.
            TimeSpan ActualPreviousDuration(TrackedTaskCorrectionAudit a)
            {
                bool? counts = null;
                if (!string.IsNullOrEmpty(a.PreviousProjectId)
                    && prevProjectsById.TryGetValue(a.PreviousProjectId, out var prevProject))
                    counts = prevProject.CountsAsTime;
                return TeamAvailabilityHoursRules.HoursFor(
                    counts, a.PreviousIsAllDay, a.PreviousStartDate, a.PreviousEndDate, a.PreviousDuration, workdayHours);
            }

            var result = tasks.Where(task =>
            {
                var roles = rolesByUser.TryGetValue(task.UserId, out var rs) ? rs : Array.Empty<string>();
                return Constants.Roles.IsVisibleInTymeTeamView(principal, roles);
            }).Select(task =>
            {
                aliasByTaskId.TryGetValue(task.TaskId, out var alias);
                auditByTaskId.TryGetValue(task.TaskId, out var audit);
                var effectiveName = alias?.Details ?? task.Details;
                var effectiveStart = alias?.StartDate ?? task.StartDate;
                var effectiveDuration = alias?.Duration ?? ActualDuration(task);
                var effectiveProject = alias?.Project ?? task.Project;
                var effectiveProjectId = alias?.ProjectId ?? task.ProjectId;
                var effectiveIsBillable = alias?.IsBillable ?? task.IsBillable;
                var monthSubmitted = submittedSet.Contains((task.UserId, task.StartDate.Year, task.StartDate.Month));

                string? originalProjectId = alias != null
                    ? task.ProjectId
                    : audit?.PreviousProjectId;
                string? originalProjectName = null;
                string? originalOrganizationName = null;
                string? originalProjectGroupName = null;
                if (alias != null)
                {
                    originalProjectName = task.Project?.Name ?? "None";
                    originalOrganizationName = task.Project?.Organization?.Name;
                    originalProjectGroupName = task.Project?.ProjectGroup?.Name;
                }
                else if (audit != null)
                {
                    if (!string.IsNullOrEmpty(audit.PreviousProjectId)
                        && prevProjectsById.TryGetValue(audit.PreviousProjectId, out var prevProject))
                    {
                        originalProjectName = prevProject.Name;
                        originalOrganizationName = prevProject.Organization?.Name;
                        originalProjectGroupName = prevProject.ProjectGroup?.Name;
                    }
                    else
                    {
                        originalProjectName = "None";
                    }
                }

                return new
                {
                    task.TaskId,
                    Details = effectiveName,
                    Duration = effectiveDuration.TotalSeconds,
                    StartDate = effectiveStart,
                    EndDate = effectiveDuration > TimeSpan.Zero ? (DateTime?)(effectiveStart + effectiveDuration) : null,
                    ProjectName = effectiveProject?.Name ?? "None",
                    ProjectSlug = effectiveProject?.Slug,
                    ProjectId = effectiveProjectId,
                    OrganizationName = effectiveProject?.Organization?.Name,
                    OrganizationId = effectiveProject?.OrganizationId,
                    ProjectGroupName = effectiveProject?.ProjectGroup?.Name,
                    ProjectGroupId = effectiveProject?.ProjectGroupId,
                    UserName = UserDisplayNameRules.Resolve(task.User?.FirstName, task.User?.LastName, task.User?.Email),
                    task.UserId,
                    IsBillable = effectiveIsBillable,
                    IsAliased = alias != null,
                    IsDirectCorrected = audit != null,
                    IsMonthSubmitted = monthSubmitted,
                    OriginalStartDate = alias != null
                        ? (DateTime?)task.StartDate
                        : audit != null ? audit.PreviousStartDate : null,
                    OriginalDurationSeconds = alias != null
                        ? (double?)ActualDuration(task).TotalSeconds
                        : audit != null ? ActualPreviousDuration(audit).TotalSeconds : null,
                    OriginalProjectId = originalProjectId,
                    OriginalProjectName = originalProjectName,
                    OriginalOrganizationName = originalOrganizationName,
                    OriginalProjectGroupName = originalProjectGroupName,
                    OriginalDetails = alias != null
                        ? task.Details
                        : audit?.PreviousDetails,
                    OriginalIsBillable = alias != null
                        ? (bool?)task.IsBillable
                        : audit != null ? audit.PreviousIsBillable : null
                };
            }).OrderByDescending(t => t.StartDate);

            return new OkObjectResult(result);
        }

        private async Task<Dictionary<string, IList<string>>> LoadRolesByUserAsync(IReadOnlyCollection<string> userIds)
        {
            if (userIds.Count == 0)
                return new Dictionary<string, IList<string>>();

            var roleRows = await (from ur in dbContext.UserRoles
                                  where userIds.Contains(ur.UserId)
                                  join r in dbContext.Roles on ur.RoleId equals r.Id
                                  select new { ur.UserId, RoleName = r.Name! })
                                 .ToListAsync();

            return roleRows
                .GroupBy(x => x.UserId)
                .ToDictionary(g => g.Key, g => (IList<string>)g.Select(x => x.RoleName).ToList());
        }

        private static (string Name, double Seconds) FindTopProject(IEnumerable<TrackedTask> tasks, double workdayHours)
        {
            var top = tasks
                .GroupBy(t => t.ProjectId)
                .Select(g => new
                {
                    Name = g.First().Project?.Name ?? "None",
                    Seconds = g.Sum(t => TeamAvailabilityHoursRules.HoursFor(
                        t.Project?.CountsAsTime, t.IsAllDay, t.StartDate, t.EndDate, t.Duration, workdayHours).TotalSeconds)
                })
                .OrderByDescending(p => p.Seconds)
                .FirstOrDefault();

            return top != null ? (top.Name, top.Seconds) : ("None", 0);
        }

        private static string GetAmountWorkTimeFormatted(double secondsSum)
        {
            TimeSpan totalTime = TimeSpan.FromSeconds(secondsSum);
            int hours = (totalTime.Days * 24) + totalTime.Hours;
            string amountWorkTimeLastMonthText = $"{hours}:{totalTime.Minutes:00}:{totalTime.Seconds:00}";
            return amountWorkTimeLastMonthText;
        }

        private async Task<bool> CallerCanViewTymeTeamReportsAsync(ClaimsPrincipal principal)
        {
            var row = await dbContext.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == Constants.SettingKeys.TymeAllowUserTeamReports);
            var allowUsers = TymeUserTeamReportsRules.IsEnabled(row?.Value);
            return Constants.Roles.CanViewTymeTeamReports(principal, allowUsers);
        }

        private async Task<HashSet<string>> ListVisibleTymeUserIdsAsync(ClaimsPrincipal principal)
        {
            var users = await dbContext.ApplicationUsers
                .Where(u => u.IsActive && !u.IsArchived)
                .Select(u => u.Id)
                .ToListAsync();
            if (users.Count == 0)
                return new HashSet<string>(StringComparer.Ordinal);

            var rolesByUser = await LoadRolesByUserAsync(users);
            var visible = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in users)
            {
                var roles = rolesByUser.TryGetValue(id, out var rs) ? rs : Array.Empty<string>();
                if (Constants.Roles.IsVisibleInTymeTeamView(principal, roles))
                    visible.Add(id);
            }

            return visible;
        }

        private static HashSet<string> ParseUserIds(string? raw)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(raw))
                return ids;

            foreach (var id in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                ids.Add(id);

            return ids;
        }

        private static ApplicationUserDto ToUserDto(ApplicationUser? user) =>
            user == null
                ? new ApplicationUserDto()
                : new ApplicationUserDto
                {
                    FirstName = user.FirstName ?? string.Empty,
                    LastName = user.LastName ?? string.Empty,
                    Username = user.Email ?? user.UserName ?? string.Empty,
                    IsActive = user.IsActive,
                    IsArchived = user.IsArchived
                };

        private async Task<double> GetWorkdayHoursAsync()
        {
            var workdayRow = await dbContext.AppSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == Constants.SettingKeys.WorkdayHours);
            return AllDayEntryRules.ParseWorkdayHours(workdayRow?.Value);
        }
    }
}
