using Microsoft.EntityFrameworkCore;
using My.DAL.Data;
using My.DAL.Models;
using My.Shared.Constants;

namespace My.Functions.Helpers
{
    /// <summary>
    /// Loads tracked tasks in a date window in one round-trip (split includes).
    /// Calendar/reports use this with a bounded window — not the unified Tasks pager
    /// (that uses <see cref="ITaskListManualStore"/> + <see cref="My.Shared.Rules.TaskListRules"/>).
    /// </summary>
    internal static class TrackedTaskRangeQuery
    {
        /// <summary>
        /// Safety only when the caller omits a date window. Date-bounded loads are uncapped
        /// so multi-year history inside a requested range is not silently truncated.
        /// </summary>
        internal const int UnboundedMaxRows = 50_000;

        private const string IncludeGraph = "Project.ProjectGroup,Project.Organization";

        internal static async Task<List<TrackedTask>> LoadAsync(
            ApplicationDbContext db,
            string userId,
            DateTime? from,
            DateTime? to,
            string? search,
            bool excludeStopwatchSessions,
            CancellationToken ct = default)
        {
            var filter = TrackedTaskListFilters.Build(userId, search, from, to, excludeStopwatchSessions);
            IQueryable<TrackedTask> query = db.TrackedTasks.AsNoTracking().Where(filter);

            foreach (var includeProperty in IncludeGraph.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                query = query.Include(includeProperty);

            query = query.AsSplitQuery().OrderByDescending(t => t.StartDate);

            // Bounded window: return everything in range (true paging is the tasklist path).
            if (from.HasValue && to.HasValue)
                return await query.ToListAsync(ct);

            return await query.Take(UnboundedMaxRows).ToListAsync(ct);
        }

        /// <summary>
        /// The filter shared by <see cref="LoadForUsersAsync"/> and
        /// <see cref="CountForUsersAsync"/> — kept in one place so the displayed total can
        /// never drift from what the paged rows actually match. No Include/OrderBy/paging —
        /// callers apply those.
        /// </summary>
        private static IQueryable<TrackedTask> FilterForUsers(
            ApplicationDbContext db,
            IReadOnlyCollection<string> userIds,
            DateTime? from,
            DateTime? to,
            string? projectId)
        {
            var idList = userIds as List<string> ?? userIds.ToList();
            return db.TrackedTasks.AsNoTracking()
                .Where(t =>
                    idList.Contains(t.UserId)
                    && (from == null || t.StartDate >= from)
                    && (to == null || t.StartDate <= to)
                    && (projectId == null || t.ProjectId == projectId));
        }

        /// <summary>
        /// Same as <see cref="LoadAsync"/> but for a set of user ids (Reports team view).
        /// Empty <paramref name="userIds"/> returns an empty list without hitting SQL.
        /// </summary>
        /// <param name="pageNumber">
        /// 1-based page of <see cref="Constants.API.Analytics.TeamReportsPageSize"/> rows,
        /// used only for the bounded-range, no-ProjectId case ("all employees" +
        /// a wide date range). The caller (GetTeamReportsAsync) pages across HTTP requests
        /// instead of this method looping internally, so one call here stays a single fast
        /// query and can't risk the (host-wide, left at default) functionTimeout.
        /// </param>
        internal static async Task<List<TrackedTask>> LoadForUsersAsync(
            ApplicationDbContext db,
            IReadOnlyCollection<string> userIds,
            DateTime? from,
            DateTime? to,
            string? projectId = null,
            int pageNumber = 1,
            CancellationToken ct = default)
        {
            if (userIds.Count == 0)
                return new List<TrackedTask>();

            IQueryable<TrackedTask> query = FilterForUsers(db, userIds, from, to, projectId);

            foreach (var includeProperty in IncludeGraph.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                query = query.Include(includeProperty);

            // Stable tiebreaker (StartDate ties happen) so paging across requests below
            // can't skip or duplicate a row across page boundaries.
            query = query.Include(t => t.User).AsSplitQuery()
                .OrderByDescending(t => t.StartDate).ThenBy(t => t.TaskId);

            if (from.HasValue && to.HasValue)
            {
                // Page every bounded request, filtered or not — a project filter
                // narrows the SQL but a wide date range can still return thousands of rows,
                // and a single round trip risks the SQL command timeout and shows no
                // progress. The client loops across HTTP requests until a short page says
                // there's no more, so the full, correct result still comes back.
                var page = pageNumber < 1 ? 1 : pageNumber;
                var skip = (page - 1) * Constants.API.Analytics.TeamReportsPageSize;
                return await query.Skip(skip).Take(Constants.API.Analytics.TeamReportsPageSize).ToListAsync(ct);
            }

            return await query.Take(UnboundedMaxRows).ToListAsync(ct);
        }

        /// <summary>
        /// Row count for the same filter as <see cref="LoadForUsersAsync"/>, with no
        /// Include/split — a bare COUNT(*) so the client can show a total up front
        /// instead of waiting for every page to finish (progress UI).
        /// </summary>
        /// <remarks>
        /// When unbounded (no From/To), <see cref="LoadForUsersAsync"/> caps at
        /// <see cref="UnboundedMaxRows"/> in one shot and can't truly page past it (it
        /// ignores <c>pageNumber</c> in that branch) — this must cap the same way, or the
        /// displayed total (uncapped) would be bigger than what actually gets fetched
        /// (silently truncated data with a progress bar that never reconciles), and if the
        /// true count ever happened to equal the page size exactly, the client would loop
        /// re-requesting the same first page as a false "next page" up to its own retry cap.
        /// </remarks>
        internal static Task<int> CountForUsersAsync(
            ApplicationDbContext db,
            IReadOnlyCollection<string> userIds,
            DateTime? from,
            DateTime? to,
            string? projectId = null,
            CancellationToken ct = default)
        {
            if (userIds.Count == 0)
                return Task.FromResult(0);

            var query = FilterForUsers(db, userIds, from, to, projectId);
            if (!(from.HasValue && to.HasValue))
                query = query.Take(UnboundedMaxRows);

            return query.CountAsync(ct);
        }
    }
}
