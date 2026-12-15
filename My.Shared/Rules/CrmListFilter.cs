using System.Globalization;

namespace My.Shared.Rules;

/// <summary>
/// The filter part of a CRM list or board request. The client builds the query string from it
/// and the server reads it back with <see cref="FromQuery"/>, so both sides share one definition.
/// A null list means "no limit on that field". Lists never hold blank ids.
/// </summary>
public sealed class CrmListFilter
{
    public const string StagesKey = "stages";
    public const string OwnersKey = "owners";
    public const string OrganizationsKey = "organizations";
    public const string OverdueKey = "overdue";
    public const string TodayKey = "today";
    public const string MineKey = "mine";
    public const string StaleKey = "stale";
    public const string FollowingKey = "following";
    public const string ClosingFromKey = "closefrom";
    public const string ClosingToKey = "closeto";
    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>The most potential ids one billing-readiness request may carry.</summary>
    public const int MaxReadinessIds = 100;


    public IReadOnlyList<string>? StageIds { get; init; }
    public IReadOnlyList<string>? OwnerIds { get; init; }
    public IReadOnlyList<string>? OrganizationIds { get; init; }
    public bool Mine { get; init; }
    public bool Stale { get; init; }
    public bool Following { get; init; }
    public bool Overdue { get; init; }
    public DateTime? Today { get; init; }
    /// <summary>Closing date range, both ends included. Closing date is the actual close, else the forecast close.</summary>
    public DateTime? ClosingFrom { get; init; }
    public DateTime? ClosingTo { get; init; }

    /// <summary>The same filter narrowed to one stage. The board uses it to load one column.</summary>
    public CrmListFilter OnlyStage(string stageId) => new()
    {
        StageIds = [stageId],
        OwnerIds = OwnerIds,
        OrganizationIds = OrganizationIds,
        Mine = Mine,
        Stale = Stale,
        Following = Following,
        Overdue = Overdue,
        Today = Today,
        ClosingFrom = ClosingFrom,
        ClosingTo = ClosingTo
    };

    /// <summary>The query-string pairs for this filter. Blank values are left out by the URL builder.</summary>
    public IEnumerable<(string Key, string? Value)> ToQuery()
    {
        yield return (StagesKey, Join(StageIds));
        yield return (OwnersKey, Join(OwnerIds));
        yield return (OrganizationsKey, Join(OrganizationIds));
        yield return (MineKey, Mine ? "true" : null);
        yield return (StaleKey, Stale ? "true" : null);
        yield return (FollowingKey, Following ? "true" : null);
        yield return (ClosingFromKey, ClosingFrom?.ToString(DateFormat, CultureInfo.InvariantCulture));
        yield return (ClosingToKey, ClosingTo?.ToString(DateFormat, CultureInfo.InvariantCulture));
        if (Overdue)
        {
            yield return (OverdueKey, "true");
            yield return (TodayKey, (Today ?? DateTime.Today).ToString(DateFormat, CultureInfo.InvariantCulture));
        }
    }

    public static CrmListFilter FromQuery(Func<string, string?> get) => new()
    {
        StageIds = Split(get(StagesKey)),
        OwnerIds = Split(get(OwnersKey)),
        OrganizationIds = Split(get(OrganizationsKey)),
        Mine = IsTrue(get(MineKey)),
        Stale = IsTrue(get(StaleKey)),
        Following = IsTrue(get(FollowingKey)),
        Overdue = IsTrue(get(OverdueKey)),
        Today = ParseDate(get(TodayKey)),
        ClosingFrom = ParseDate(get(ClosingFromKey)),
        ClosingTo = ParseDate(get(ClosingToKey))
    };

    private static DateTime? ParseDate(string? value) =>
        DateTime.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static string? Join(IReadOnlyList<string>? values) =>
        values is { Count: > 0 } ? string.Join(',', values) : null;

    /// <summary>Splits a comma list. Blank, repeated and whitespace-only entries are dropped. Empty gives null.</summary>
    public static List<string>? Split(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return parts.Count == 0 ? null : parts;
    }
}
