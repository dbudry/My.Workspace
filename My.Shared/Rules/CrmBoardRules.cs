using My.Shared.Dtos.Crm;

namespace My.Shared.Rules;

public sealed record CrmBoardColumnTotals(int Count, decimal Total, decimal Weighted);

/// <summary>Small rules for the pipeline board: column totals and what a drop needs.</summary>
public static class CrmBoardRules
{
    /// <summary>
    /// Count, deal amounts added up as entered, and the forecast amounts added up. The forecast is the same
    /// per-potential number the dashboard and report use, so a typed override counts here too.
    /// </summary>
    public static CrmBoardColumnTotals Totals(IEnumerable<PotentialListItemDto> items)
    {
        var rows = items.ToList();
        return new CrmBoardColumnTotals(
            rows.Count,
            rows.Sum(row => row.Amount ?? 0m),
            rows.Sum(row => CrmStageRules.EffectiveForecast(row.Amount, row.Probability, row.ExpectedRevenue)));
    }

    /// <summary>A drop moves a potential only when it lands in a different stage.</summary>
    public static bool IsMove(string? fromStageId, string? toStageId) =>
        !string.IsNullOrEmpty(toStageId) && !string.Equals(fromStageId, toStageId, StringComparison.Ordinal);

    /// <summary>A drop on a Closed Lost stage must ask for a lost reason first.</summary>
    public static bool NeedsLostReason(string? targetOutcome) =>
        string.Equals(targetOutcome, CrmStageRules.ClosedLost, StringComparison.Ordinal);
}
