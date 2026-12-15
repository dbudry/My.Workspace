using System.Text.Json;

namespace My.Shared.Rules;

/// <summary>
/// Small name-only lists a CRM Manager edits in Settings: lost reasons and sources.
/// A name in use on a potential cannot be removed or renamed until those potentials move off it.
/// </summary>
public static class CrmPickListRules
{
    public const int ItemMaxLength = 100;

    public static readonly IReadOnlyList<string> DefaultLostReasons =
        ["Price", "Lost to competitor", "No budget", "No decision", "Timing", "Not a fit"];

    public static readonly IReadOnlyList<string> DefaultSources =
        ["Referral", "Existing customer", "Website", "Trade show", "Cold outreach", "Partner"];

    /// <summary>Ways an invoice reaches the customer. Used until a Manager saves their own list.</summary>
    public static readonly IReadOnlyList<string> DefaultInvoicingMethods =
        ["Postal mail"];

    /// <summary>Lists always read alphabetically, whatever order they were saved in.</summary>
    public static List<string> Sort(IEnumerable<string> items) =>
        items.OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToList();

    public static IReadOnlyList<string> Parse(string? json, IReadOnlyList<string> defaults)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Sort(defaults);

        try
        {
            var parsed = JsonSerializer.Deserialize<List<string>>(json);
            var list = Clean(parsed ?? [])
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Sort(list.Count == 0 ? defaults : list);
        }
        catch (JsonException)
        {
            return Sort(defaults);
        }
    }

    public static string Serialize(IEnumerable<string> items) => JsonSerializer.Serialize(Sort(items));

    /// <summary>Trims each name. Does not drop blanks, so ValidateUpdate can report them.</summary>
    public static List<string> Clean(IEnumerable<string?> items) =>
        items.Select(item => item?.Trim() ?? "").ToList();

    /// <summary>Blank becomes null. A match returns the stored spelling. An unknown name returns null.</summary>
    public static string? Canonical(string? value, IReadOnlyList<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return allowed.FirstOrDefault(item => string.Equals(item, value.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns a message when the proposed list is not acceptable, otherwise null.</summary>
    public static string? ValidateUpdate(
        string label,
        IReadOnlyList<string> proposed,
        IReadOnlyDictionary<string, int> usageByName)
    {
        if (proposed.Count == 0)
            return $"At least one {label} is required.";

        var names = new List<string>();
        foreach (var raw in proposed)
        {
            var name = raw?.Trim() ?? "";
            if (name.Length == 0)
                return $"The {label} name is required.";
            if (name.Length > ItemMaxLength)
                return $"\"{name}\" can't exceed {ItemMaxLength} characters.";
            if (names.Any(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
                return $"\"{name}\" is listed more than once.";
            names.Add(name);
        }

        foreach (var pair in usageByName)
        {
            if (pair.Value <= 0 || string.IsNullOrWhiteSpace(pair.Key))
                continue;
            if (names.Any(name => string.Equals(name, pair.Key, StringComparison.OrdinalIgnoreCase)))
                continue;
            return pair.Value == 1
                ? $"Cannot remove \"{pair.Key}\": 1 potential still uses it. Change that potential first."
                : $"Cannot remove \"{pair.Key}\": {pair.Value} potentials still use it. Change those potentials first.";
        }

        return null;
    }

    /// <summary>A Closed Lost potential must carry a lost reason from the list.</summary>
    public static string? LostReasonProblem(string? stageOutcome, string? lostReason, IReadOnlyList<string> allowed)
    {
        if (!string.Equals(stageOutcome, CrmStageRules.ClosedLost, StringComparison.Ordinal))
            return null;
        if (string.IsNullOrWhiteSpace(lostReason))
            return "Choose a lost reason before closing a potential as lost.";
        return Canonical(lostReason, allowed) == null ? "The lost reason isn't in the list." : null;
    }

    /// <summary>The stored lost reason. Only a Closed Lost potential keeps one.</summary>
    public static string? ResolveLostReason(string? stageOutcome, string? lostReason, IReadOnlyList<string> allowed) =>
        string.Equals(stageOutcome, CrmStageRules.ClosedLost, StringComparison.Ordinal)
            ? Canonical(lostReason, allowed)
            : null;

    /// <summary>Source is optional. When given it must be in the list.</summary>
    public static string? SourceProblem(string? source, IReadOnlyList<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;
        return Canonical(source, allowed) == null ? "The source isn't in the list." : null;
    }
}
