using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Functions.Services;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;

namespace My.Functions;

public partial class CrmFunctions
{
    [Function("GetCrmDashboard")]
    public async Task<IActionResult> GetDashboardAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmdashboard")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out _) is { } denied) return denied;

        var rollups = await (
            from stage in db.CrmStages.AsNoTracking()
            join potential in db.Potentials.AsNoTracking().Where(row => !row.IsArchived)
                on stage.CrmStageId equals potential.CrmStageId into potentials
            orderby stage.SortOrder
            select new StageRollup
            {
                CrmStageId = stage.CrmStageId,
                Name = stage.Name,
                Outcome = stage.Outcome,
                SortOrder = stage.SortOrder,
                ColorHex = stage.ColorHex,
                Count = potentials.Count(),
                Forecast = potentials.Sum(row => (decimal?)row.Amount) ?? 0m,
                Weighted = potentials.Sum(row => (decimal?)(row.ExpectedRevenue ?? (row.Amount ?? 0m) * row.Probability / 100m)) ?? 0m
            }).ToListAsync();

        var stages = rollups.Select(row => new CrmDashboardStageDto
        {
            CrmStageId = row.CrmStageId,
            Name = row.Name,
            Outcome = row.Outcome,
            SortOrder = row.SortOrder,
            ColorHex = row.ColorHex,
            Count = row.Count,
            ForecastRevenue = row.Forecast,
            ExpectedRevenue = row.Weighted
        }).ToList();

        var openRollups = rollups.Where(row => !CrmStageRules.IsClosed(row.Outcome)).ToList();
        var openWeighted = openRollups.Sum(row => row.Weighted);

        // Plain columns only. Stale is counted in SQL below, so no per-row activity subqueries here.
        var metricRows = await db.Potentials.AsNoTracking()
            .Where(potential => !potential.IsArchived)
            .Select(potential => new
            {
                Outcome = potential.Stage!.Outcome,
                potential.Amount,
                potential.Probability,
                potential.ExpectedRevenue,
                potential.ExpectedCloseDate,
                potential.ActualCloseDate,
                potential.CreatedAt,
                potential.NextAction,
                potential.NextActionDue
            })
            .ToListAsync();
        var metrics = metricRows.Select(row => new CrmMetricPotential(
            row.Outcome,
            row.Amount ?? 0m,
            row.Probability,
            CrmStageRules.EffectiveForecast(row.Amount, row.Probability, row.ExpectedRevenue),
            row.ExpectedCloseDate,
            row.ActualCloseDate,
            row.CreatedAt,
            row.NextActionDue,
            !string.IsNullOrWhiteSpace(row.NextAction))).ToList();
        // The browser sends its own calendar day so "overdue" matches the list and the board.
        var today = TryReadToday(req.Query["today"]) ?? DateTime.UtcNow.Date;
        var staleDays = await StaleDaysAsync();
        var staleCount = await db.Potentials.AsNoTracking()
            .Where(potential => !potential.IsArchived)
            .Where(CrmPotentialQueries.IsStale(DateTimeOffset.UtcNow, staleDays))
            .CountAsync();

        return new OkObjectResult(new CrmDashboardDto
        {
            Stages = stages,
            OpenExpectedRevenue = openWeighted,
            OpenCount = openRollups.Sum(row => row.Count),
            OpenForecastRevenue = openRollups.Sum(row => row.Forecast),
            WonCount = rollups.Where(row => CrmStageRules.IsWonLike(row.Outcome)).Sum(row => row.Count),
            LostCount = rollups.Where(row => row.Outcome == CrmStageRules.ClosedLost).Sum(row => row.Count),
            WinRatePercent = CrmMetricsRules.WinRatePercent(metrics),
            AverageDaysToClose = CrmMetricsRules.AverageDaysToClose(metrics),
            OverdueCount = CrmMetricsRules.OverdueCount(metrics, today),
            StaleCount = staleCount,
            StaleDays = staleDays,
            ForecastByMonth = CrmMetricsRules.ForecastByMonth(metrics, today)
                .Select(bucket => new CrmDashboardForecastDto
                {
                    Label = bucket.Label,
                    Count = bucket.Count,
                    ForecastRevenue = bucket.Total,
                    ExpectedRevenue = bucket.Weighted
                }).ToList()
        });
    }

    [Function("GetCrmReport")]
    public async Task<IActionResult> GetReportAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmreport")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out _) is { } denied) return denied;

        var query = HttpListQueryParser.ParseListQuery(req);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        if (!TryParseReportFilter(req, search, out var filter, out var filterError))
            return new BadRequestObjectResult(filterError);

        var rows = FilterReportPotentials(filter);
        var total = await rows.CountAsync();
        var pageSize = query.EffectivePageSize;
        var page = query.PageNumber < 1 ? 1 : query.PageNumber;

        var today = TryReadToday(req.Query["today"]) ?? DateTime.UtcNow.Date;
        var items = await BuildReportRowsAsync(rows, today, (page - 1) * pageSize, pageSize, query.SortBy, query.SortDescending);
        return Page(items, total, pageSize, page);
    }

    /// <summary>The Report grid as a colored file (Excel or PDF — a CSV can't carry color). Capped like the client's own CSV export so a huge match doesn't build an enormous file.</summary>
    private const int MaxReportExportRows = 10_000;

    [Function("GetCrmReportExport")]
    public async Task<IActionResult> GetReportExportAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmreportexport")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out _) is { } denied) return denied;

        var format = (req.Query["format"] ?? "").Trim().ToLowerInvariant();
        if (format is not ("xlsx" or "pdf"))
            return new BadRequestObjectResult("Export format must be xlsx or pdf.");
        var query = HttpListQueryParser.ParseListQuery(req);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        if (!TryParseReportFilter(req, search, out var filter, out var filterError))
            return new BadRequestObjectResult(filterError);

        var highlight = string.Equals(req.Query["highlight"], "true", StringComparison.OrdinalIgnoreCase);
        var rows = FilterReportPotentials(filter);
        var total = await rows.CountAsync();
        if (total > MaxReportExportRows)
            return new BadRequestObjectResult("Too many rows match to export at once. Narrow the filter.");

        var today = TryReadToday(req.Query["today"]) ?? DateTime.UtcNow.Date;
        var items = await BuildReportRowsAsync(rows, today, skip: null, take: null);
        var (bytes, contentType) = format == "xlsx"
            ? (CrmReportExportService.BuildExcel(items, highlight), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            : (CrmReportExportService.BuildPdf(items, highlight), "application/pdf");

        return new FileContentResult(bytes, contentType)
        {
            FileDownloadName = CrmCsvRules.ReportFileName(DateTime.Today, format)
        };
    }

    private sealed record ReportFilter(IReadOnlyList<string>? StageIds, string? Search, DateTime? FromDate, DateTime? ToDate);

    private static readonly ReportFilter EmptyReportFilter = new(null, null, null, null);

    private bool TryParseReportFilter(HttpRequestData req, string? search, out ReportFilter filter, out string? error)
    {
        // "stage" is a comma list of stage ids. Missing or blank means every stage.
        var stageIds = CrmListFilter.Split(req.Query["stage"]);
        if (!TryParseDate(req.Query["from"], out var fromDate, out var fromError))
        {
            filter = EmptyReportFilter;
            error = fromError;
            return false;
        }

        if (!TryParseDate(req.Query["to"], out var toDate, out var toError))
        {
            filter = EmptyReportFilter;
            error = toError;
            return false;
        }

        if (fromDate != null && toDate != null && fromDate > toDate)
        {
            filter = EmptyReportFilter;
            error = "Closing date range is backwards.";
            return false;
        }

        filter = new ReportFilter(stageIds, search, fromDate, toDate);
        error = null;
        return true;
    }

    private IQueryable<Potential> FilterReportPotentials(ReportFilter filter)
    {
        var rows = db.Potentials.AsNoTracking().Where(potential => !potential.IsArchived);
        rows = ApplyStageIds(rows, filter.StageIds);
        if (filter.Search != null)
        {
            var search = filter.Search;
            rows = rows.Where(potential =>
                potential.Name.Contains(search)
                || (potential.Description != null && potential.Description.Contains(search))
                || db.Organizations.Any(org =>
                    org.OrganizationId == potential.OrganizationId && org.Name.Contains(search))
                || db.Departments.Any(dept =>
                    dept.DepartmentId == potential.DepartmentId && dept.Name.Contains(search)));
        }

        return ApplyClosingRange(rows, filter.FromDate, filter.ToDate);
    }

    /// <summary>
    /// Orders report rows by a column key (the client's column keys). An unknown or blank key keeps the default:
    /// closing date, oldest first, rows with no closing date last. Ties fall back to closing date, then name.
    /// </summary>
    internal static IQueryable<Potential> ApplyReportSort(IQueryable<Potential> rows, string? sortBy, bool descending)
    {
        IOrderedQueryable<Potential> Order<TKey>(System.Linq.Expressions.Expression<Func<Potential, TKey>> key) =>
            descending ? rows.OrderByDescending(key) : rows.OrderBy(key);

        IOrderedQueryable<Potential>? first = sortBy switch
        {
            "account" => Order(potential => potential.Organization!.Name),
            "potential" => Order(potential => potential.Name),
            "description" => Order(potential => potential.Description),
            "stage" => Order(potential => potential.Stage!.Name),
            "probability" => Order(potential => potential.Probability),
            "amount" => Order(potential => potential.Amount),
            "expectedRevenue" => Order(potential => potential.ExpectedRevenue ?? (potential.Amount ?? 0m) * potential.Probability / 100m),
            "closingDate" => descending
                ? rows.OrderBy(potential => (potential.ActualCloseDate ?? potential.ExpectedCloseDate) == null)
                    .ThenByDescending(potential => potential.ActualCloseDate ?? potential.ExpectedCloseDate)
                : null,
            _ => null
        };

        if (first == null)
            first = rows.OrderBy(potential => (potential.ActualCloseDate ?? potential.ExpectedCloseDate) == null)
                .ThenBy(potential => potential.ActualCloseDate ?? potential.ExpectedCloseDate);
        else if (sortBy != "closingDate")
            first = first.ThenBy(potential => (potential.ActualCloseDate ?? potential.ExpectedCloseDate) == null)
                .ThenBy(potential => potential.ActualCloseDate ?? potential.ExpectedCloseDate);

        return first.ThenBy(potential => potential.Name);
    }

    private async Task<List<CrmReportRowDto>> BuildReportRowsAsync(
        IQueryable<Potential> rows, DateTime today, int? skip, int? take, string? sortBy = null, bool sortDescending = false)
    {
        var ordered = ApplyReportSort(rows, sortBy, sortDescending);
        if (skip != null)
            ordered = ordered.Skip(skip.Value);
        if (take != null)
            ordered = ordered.Take(take.Value);

        var rawRows = await ordered
            .Select(potential => new
            {
                potential.PotentialId,
                AccountName = potential.Organization!.Name,
                DepartmentName = db.Departments
                    .Where(dept => dept.DepartmentId == potential.DepartmentId)
                    .Select(dept => dept.Name)
                    .FirstOrDefault(),
                potential.Name,
                potential.Description,
                StageName = potential.Stage!.Name,
                StageOutcome = potential.Stage!.Outcome,
                StageColorHex = potential.Stage!.ColorHex,
                StageStaleDaysOverride = potential.Stage!.StaleDaysOverride,
                potential.Probability,
                potential.Amount,
                potential.ExpectedRevenue,
                ClosingDate = potential.ActualCloseDate ?? potential.ExpectedCloseDate,
                potential.UpdatedAt,
                potential.NextAction,
                potential.NextActionDue,
                Status = db.PotentialStatuses
                    .Where(status => status.PotentialId == potential.PotentialId)
                    .OrderByDescending(status => status.StatusDate)
                    .ThenByDescending(status => status.CreatedAt)
                    .Select(status => status.Body)
                    .FirstOrDefault()
            })
            .ToListAsync();

        var now = DateTimeOffset.UtcNow;
        var defaultStaleDays = await StaleDaysAsync();
        // Same activity rule as the list: an edit, status, discussion post or attachment.
        var latestActivity = await LatestActivityAsync(rawRows.Select(row => row.PotentialId).ToList());
        return rawRows.Select(row => new CrmReportRowDto
        {
            PotentialId = row.PotentialId,
            AccountName = AccountNameRules.Compose(row.AccountName, row.DepartmentName),
            PotentialName = row.Name,
            Description = row.Description,
            StageName = row.StageName,
            StageColorHex = row.StageColorHex,
            Probability = row.Probability,
            Amount = row.Amount,
            ExpectedRevenue = CrmStageRules.EffectiveForecast(row.Amount, row.Probability, row.ExpectedRevenue),
            ClosingDate = row.ClosingDate,
            Status = row.Status,
            Overdue = !string.IsNullOrWhiteSpace(row.NextAction) && CrmNextActionRules.IsOverdue(row.NextActionDue, row.StageOutcome, today),
            Stale = CrmStaleRules.IsStale(
                CrmStaleRules.LastActivity(row.UpdatedAt, latestActivity.TryGetValue(row.PotentialId, out var activityAt) ? activityAt : null),
                row.StageOutcome,
                now,
                CrmStaleRules.EffectiveStaleDays(row.StageStaleDaysOverride, defaultStaleDays))
        }).ToList();
    }

    /// <summary>The caller's calendar day (yyyy-MM-dd). Blank, malformed or more than a day off UTC gives null.</summary>
    internal static DateTime? TryReadToday(string? value)
    {
        if (!DateTime.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed))
            return null;
        return Math.Abs((parsed.Date - DateTime.UtcNow.Date).TotalDays) <= 1 ? parsed.Date : null;
    }

    private static bool TryParseDate(string? value, out DateTime? date, out string? error)
    {
        date = null;
        error = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!DateTime.TryParse(value, out var parsed))
        {
            error = "Closing date is not a date.";
            return false;
        }

        date = parsed.Date;
        return true;
    }

    private sealed class StageRollup
    {
        public string CrmStageId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Outcome { get; set; } = "";
        public int SortOrder { get; set; }
        public string? ColorHex { get; set; }
        public int Count { get; set; }
        public decimal Forecast { get; set; }
        public decimal Weighted { get; set; }
    }
}
