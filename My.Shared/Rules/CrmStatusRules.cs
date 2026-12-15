using My.Shared.Dtos.Crm;

namespace My.Shared.Rules;

/// <summary>Filtering for the potential's Status panel, which lists statuses from every stage.</summary>
public static class CrmStatusRules
{
    /// <summary>Statuses newest first (status date, then when it was added), optionally for one stage and/or matching a text search.</summary>
    public static List<PotentialStatusDto> Filter(IEnumerable<PotentialStatusDto> statuses, string? stageId, string? search, bool newestFirst = true)
    {
        var text = search?.Trim();
        var matches = statuses
            .Where(status => string.IsNullOrEmpty(stageId) || status.CrmStageId == stageId)
            .Where(status => string.IsNullOrEmpty(text)
                || status.Body.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (status.CreatedByName?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();
        return (newestFirst
                ? matches.OrderByDescending(status => status.StatusDate).ThenByDescending(status => status.CreatedAt)
                : matches.OrderBy(status => status.StatusDate).ThenBy(status => status.CreatedAt))
            .ToList();
    }

    /// <summary>
    /// Statuses grouped by stage. Groups follow the pipeline order (reversed when newest first, so the latest stage
    /// leads); inside a group the statuses follow the same date direction. Stages not in the pipeline go last.
    /// </summary>
    public static List<(string StageId, string StageName, List<PotentialStatusDto> Items)> GroupByStage(
        IEnumerable<PotentialStatusDto> statuses, IReadOnlyList<string> stageOrder, bool newestFirst = true)
    {
        int Index(string stageId)
        {
            var i = stageOrder.ToList().IndexOf(stageId);
            return i < 0 ? int.MaxValue : i;
        }

        var groups = Filter(statuses, null, null, newestFirst)
            .GroupBy(status => status.CrmStageId)
            .Select(group => (StageId: group.Key, StageName: group.First().StageName, Items: group.ToList()));
        return (newestFirst ? groups.OrderByDescending(g => Index(g.StageId) == int.MaxValue ? -1 : Index(g.StageId))
                : groups.OrderBy(g => Index(g.StageId))).ToList();
    }

    /// <summary>How many statuses each stage has, for the stage filter chips. Stages with none are left out.</summary>
    public static List<(string StageId, string StageName, int Count)> StageCounts(IEnumerable<PotentialStatusDto> statuses) =>
        statuses.GroupBy(status => status.CrmStageId)
            .Select(group => (group.Key, group.First().StageName, group.Count()))
            .ToList();
}
