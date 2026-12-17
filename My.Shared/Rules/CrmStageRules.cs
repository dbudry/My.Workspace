namespace My.Shared.Rules;

/// <summary>
/// Stage outcomes and the seven rows inserted by the CRM potentials migration.
/// Names, percents, and order after that live in CrmStages and are not fixed here.
/// </summary>
public static class CrmStageRules
{
    public const string Open = "Open";
    public const string ClosedWon = "Closed Won";
    public const string ClosedLost = "Closed Lost";
    /// <summary>A won deal that is being or has been billed. Comes after Closed Won in the pipeline.</summary>
    public const string Billable = "Billable";

    public const int NameMaxLength = 50;
    public const int OutcomeMaxLength = 20;
    public const int ProbabilityMin = 0;
    public const int ProbabilityMax = 100;

    public const string LeadId = "11150000-0000-4000-8000-000000000001";
    public const string QualifiedId = "11150000-0000-4000-8000-000000000002";
    public const string ValuePropositionId = "11150000-0000-4000-8000-000000000003";
    public const string ProposalId = "11150000-0000-4000-8000-000000000004";
    public const string NegotiationId = "11150000-0000-4000-8000-000000000005";
    public const string ClosedWonId = "11150000-0000-4000-8000-000000000006";
    public const string ClosedLostId = "11150000-0000-4000-8000-000000000007";
    public const string BillableId = "11150000-0000-4000-8000-000000000008";

    public static readonly string[] Outcomes = [Open, ClosedWon, Billable, ClosedLost];

    public static readonly CrmStageSeed[] Seeds =
    [
        new(LeadId, "Lead", 5, Open, 0),
        new(QualifiedId, "Qualified", 10, Open, 1),
        new(ValuePropositionId, "Value Proposition", 30, Open, 2),
        new(ProposalId, "Proposal", 50, Open, 3),
        new(NegotiationId, "Negotiation", 70, Open, 4),
        new(ClosedWonId, "Closed Won", 100, ClosedWon, 5),
        new(ClosedLostId, "Closed Lost", 0, ClosedLost, 6)
    ];

    public static bool IsClosed(string? outcome) =>
        IsWonLike(outcome) || string.Equals(outcome, ClosedLost, StringComparison.Ordinal);

    /// <summary>Closed Won or Billable. Every "did we win it" check goes through here.</summary>
    public static bool IsWonLike(string? outcome) =>
        string.Equals(outcome, ClosedWon, StringComparison.Ordinal)
        || string.Equals(outcome, Billable, StringComparison.Ordinal);

    /// <summary>
    /// An outcome change is blocked while a potential sits in that stage — moving potentials out
    /// first keeps their won/lost history from silently changing underneath them.
    /// </summary>
    public static bool OutcomeChangeBlocked(bool outcomeChanged, bool potentialsInStage) =>
        outcomeChanged && potentialsInStage;

    public static bool TryCanonicalOutcome(string? value, out string canonical)
    {
        var match = Outcomes.FirstOrDefault(outcome =>
            string.Equals(outcome, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        canonical = match ?? string.Empty;
        return match != null;
    }

    public static decimal ExpectedRevenue(decimal? amount, int probability) =>
        Math.Round((amount ?? 0m) * probability / 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The forecast number every screen shows for a potential. The stored value wins (it is the typed
    /// value when manual, and the saved Amount x Probability otherwise). A row that never had one
    /// stored, such as a potential created before the column existed, falls back to Amount x Probability.
    /// </summary>
    public static decimal EffectiveForecast(decimal? amount, int probability, decimal? stored) =>
        stored ?? ExpectedRevenue(amount, probability);

    /// <summary>Single source of truth for Create/Update/stage-move: when Expected Revenue isn't
    /// manually overridden and auto-calc is on, the server always recomputes it from Amount x
    /// Probability rather than trusting whatever the caller sent - closing the gap where a stale
    /// client-sent value could otherwise slip through on Create/Update only when non-null.</summary>
    public static decimal? ResolveExpectedRevenue(
        decimal? clientValue, decimal? amount, int probability, bool isManual, bool autoCalculateEnabled) =>
        !isManual && autoCalculateEnabled ? ExpectedRevenue(amount, probability) : clientValue;

    public static DateTime? ClosingDate(DateTime? actualClose, DateTime? forecastClose) =>
        actualClose ?? forecastClose;

    /// <summary>
    /// Actual close date after a board or bulk move. A closed stage keeps an existing date or takes today.
    /// An open stage clears it.
    /// </summary>
    public static DateTime? ResolveActualCloseOnMove(string? newOutcome, DateTime? current, DateTime today) =>
        IsClosed(newOutcome) ? (current?.Date ?? today.Date) : null;

    /// <summary>
    /// Actual close date after a form save. An open stage never has one, so a reopened potential loses
    /// its old date. A closed stage keeps the date sent, and takes today when the stage just changed
    /// into a closed outcome and no date was sent.
    /// </summary>
    public static DateTime? ResolveActualClose(
        bool stageChanged,
        string? newOutcome,
        DateTime? requested,
        DateTime today)
    {
        if (!IsClosed(newOutcome))
            return null;
        if (stageChanged && requested == null)
            return today.Date;
        return requested?.Date;
    }
}

public sealed record CrmStageSeed(string Id, string Name, int DefaultProbability, string Outcome, int SortOrder);
