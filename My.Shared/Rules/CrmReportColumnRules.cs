namespace My.Shared.Rules;

/// <summary>
/// Pure ordering logic for a persisted, reorderable column list (e.g. the CRM Report's
/// Columns picker). Kept generic/reusable — not CRM-specific — so any other grid that lets a
/// user reorder its own columns can use the same two operations.
/// </summary>
public static class CrmReportColumnRules
{
    /// <summary>
    /// Reconciles a saved column order against the column keys that actually exist today: drops
    /// keys that no longer exist (a column was removed since the user last saved their order),
    /// and appends any new keys not yet in the saved order (a column was added since), so a new
    /// column still shows up instead of silently disappearing.
    /// </summary>
    public static List<string> NormalizeOrder(IReadOnlyList<string> knownKeys, string[]? savedOrder)
    {
        if (savedOrder == null || savedOrder.Length == 0)
            return knownKeys.ToList();

        var known = knownKeys.ToHashSet();
        var seen = new HashSet<string>();
        var ordered = savedOrder.Where(key => known.Contains(key) && seen.Add(key)).ToList();
        ordered.AddRange(knownKeys.Where(k => !seen.Contains(k)));
        return ordered;
    }

    /// <summary>Swaps <paramref name="key"/> with its neighbor one step in <paramref name="direction"/> (-1 or 1). No-op at either end.</summary>
    public static void Move(List<string> order, string key, int direction)
    {
        var index = order.IndexOf(key);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= order.Count)
            return;
        (order[index], order[target]) = (order[target], order[index]);
    }
}
