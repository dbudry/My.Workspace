using System.Linq.Expressions;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Functions.Authorization;
using My.Functions.Helpers;
using My.Shared.Dtos.Crm;
using My.Shared.Helpers;
using My.Shared.Rules;

namespace My.Functions;

public partial class CrmFunctions
{
    /// <summary>
    /// Totals for the whole filter (not one page), per-stage totals for the board headers, and the owner
    /// and account pickers. The pickers ignore the filter so a choice never disappears from its own list.
    /// </summary>
    [Function("GetCrmListSummary")]
    public async Task<IActionResult> GetListSummaryAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "crmlistsummary")] HttpRequestData req)
    {
        var principal = new ClaimsPrincipal(req.Identities);
        if (AuthGates.RequireCrmRead(principal, out var userId) is { } denied) return denied;

        var query = ListQueryUrlBuilder.FromNameValueCollection(req.Query);
        var filter = CrmListFilter.FromQuery(key => req.Query[key]);
        var (rows, _) = await FilterRowsAsync(query, filter, userId);

        // One grouped query: the overall totals are the sum of the stage rows.
        var stageRows = await rows
            .GroupBy(p => p.CrmStageId)
            .Select(g => new CrmStageTotalsDto
            {
                CrmStageId = g.Key,
                Count = g.Count(),
                Total = g.Sum(p => p.Amount ?? 0m),
                Weighted = g.Sum(p => p.ExpectedRevenue ?? (p.Amount ?? 0m) * p.Probability / 100m)
            })
            .ToListAsync();

        var everyone = db.Potentials.AsNoTracking().Where(p => query.IncludeArchived || !p.IsArchived);
        var ownerIds = await everyone
            .Where(p => p.OwnerUserId != null && p.OwnerUserId != "")
            .Select(p => p.OwnerUserId!)
            .Distinct()
            .ToListAsync();
        var ownerNames = await OwnerNamesAsync(ownerIds);
        var organizations = await (
            from p in everyone
            where p.OrganizationId != null
            join org in db.Organizations.AsNoTracking() on p.OrganizationId equals org.OrganizationId
            select new CrmListChoiceDto { Id = org.OrganizationId, Name = org.Name })
            .Distinct()
            .ToListAsync();

        return new OkObjectResult(new CrmListSummaryDto
        {
            Count = stageRows.Sum(row => row.Count),
            Total = stageRows.Sum(row => row.Total),
            Weighted = stageRows.Sum(row => row.Weighted),
            Stages = stageRows,
            Owners = ownerNames
                .Select(pair => new CrmListChoiceDto { Id = pair.Key, Name = pair.Value })
                .OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Organizations = organizations.OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase).ToList()
        });
    }

    /// <summary>
    /// Closing date is the actual close, else the forecast close. Both ends are included (the columns are SQL
    /// <c>date</c>, so there is no time part). A potential with no closing date is left out once either end is set.
    /// </summary>
    internal static IQueryable<Potential> ApplyClosingRange(IQueryable<Potential> rows, DateTime? from, DateTime? to)
    {
        if (from is { } start)
            rows = rows.Where(p => (p.ActualCloseDate ?? p.ExpectedCloseDate) >= start);
        if (to is { } end)
            rows = rows.Where(p => (p.ActualCloseDate ?? p.ExpectedCloseDate) <= end);
        return rows;
    }

    /// <summary>A null or empty list is no filter. Callers that mean "none picked" must skip the request instead.</summary>
    internal static IQueryable<Potential> ApplyStageIds(IQueryable<Potential> rows, IReadOnlyList<string>? stageIds) =>
        stageIds is { Count: > 0 } ? rows.Where(p => stageIds.Contains(p.CrmStageId)) : rows;

    /// <summary>Every list filter the list, the board and the summary share, applied to one query.</summary>
    private async Task<(IQueryable<Potential> Rows, (bool SystemDefault, bool? PersonalDefault)? FollowDefaults)> FilterRowsAsync(
        My.Shared.Dtos.Paging.ListQueryParameters query,
        CrmListFilter filter,
        string userId)
    {
        var rows = db.Potentials.AsNoTracking().Where(p => query.IncludeArchived || !p.IsArchived);

        rows = ApplyStageIds(rows, filter.StageIds);

        if (filter.OrganizationIds is { Count: > 0 } organizationIds)
            rows = rows.Where(p => p.OrganizationId != null && organizationIds.Contains(p.OrganizationId));

        if (filter.OwnerIds is { Count: > 0 } owners)
        {
            rows = rows.Where(p => p.OwnerUserId != null && owners.Contains(p.OwnerUserId));
        }

        if (filter.Mine)
            rows = rows.Where(p => p.OwnerUserId == userId);

        rows = ApplyClosingRange(rows, filter.ClosingFrom, filter.ClosingTo);

        if (filter.Overdue)
        {
            var today = filter.Today ?? DateTime.UtcNow.Date;
            rows = rows.Where(CrmPotentialQueries.IsOverdue(today));
        }

        if (filter.Stale)
            rows = rows.Where(CrmPotentialQueries.IsStale(DateTimeOffset.UtcNow, await StaleDaysAsync()));

        (bool SystemDefault, bool? PersonalDefault)? followDefaults = null;
        if (filter.Following)
        {
            followDefaults = await FollowDefaultsAsync(userId);
            rows = FollowingOnlyQuery(rows, userId, followDefaults.Value);
        }

        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        if (search != null)
            rows = rows.Where(p => p.Name.Contains(search));

        return (rows, followDefaults);
    }

    /// <summary>
    /// Server-side sort. A group puts its key first so each group's rows sit together across pages.
    /// Last activity sorts by the last edit time; the page itself shows the fuller activity time.
    /// </summary>
    private IQueryable<PotentialListItemDto> OrderList(IQueryable<PotentialListItemDto> items, string? sort, bool descending, string? group)
    {
        IOrderedQueryable<PotentialListItemDto>? ordered = null;

        void Add<TKey>(Expression<Func<PotentialListItemDto, TKey>> key, bool descending = false) =>
            ordered = ordered == null
                ? (descending ? items.OrderByDescending(key) : items.OrderBy(key))
                : (descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key));

        switch (CrmListViewRules.NormalizeGroup(group))
        {
            case CrmListViewRules.GroupAccount:
                Add(item => item.AccountName == null);
                Add(item => item.AccountName);
                break;
            case CrmListViewRules.GroupOwner:
                Add(item => item.OwnerUserId == null || item.OwnerUserId == "");
                Add(item => db.Users.Where(user => user.Id == item.OwnerUserId).Select(user => user.FirstName).FirstOrDefault());
                Add(item => db.Users.Where(user => user.Id == item.OwnerUserId).Select(user => user.LastName).FirstOrDefault());
                Add(item => item.OwnerUserId);
                break;
            case CrmListViewRules.GroupStage:
                Add(item => item.StageSortOrder);
                break;
        }

        switch (CrmListViewRules.NormalizeSort(sort))
        {
            case CrmListViewRules.SortCloseDate:
                Add(item => item.ExpectedCloseDate == null);
                Add(item => item.ExpectedCloseDate, descending);
                break;
            case CrmListViewRules.SortAmount:
                Add(item => item.Amount == null);
                Add(item => item.Amount, descending);
                break;
            case CrmListViewRules.SortActivity:
                Add(item => item.LastActivityAt, descending);
                break;
            case CrmListViewRules.SortName:
                Add(item => item.Name, descending);
                break;
            case CrmListViewRules.SortAccount:
                Add(item => item.AccountName == null);
                Add(item => item.AccountName, descending);
                break;
            case CrmListViewRules.SortStage:
                Add(item => item.StageSortOrder, descending);
                break;
            default:
                Add(item => item.NextActionDue == null);
                Add(item => item.NextActionDue, descending);
                break;
        }

        Add(item => item.Name);
        Add(item => item.PotentialId);
        return ordered!;
    }
}
