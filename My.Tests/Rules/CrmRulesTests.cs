using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmRulesTests
{
    [Theory]
    [InlineData("open", CrmStageRules.Open)]
    [InlineData("CLOSED WON", CrmStageRules.ClosedWon)]
    [InlineData("closed lost", CrmStageRules.ClosedLost)]
    public void Outcome_accepts_known_values_ignoring_case(string input, string expected)
    {
        Assert.True(CrmStageRules.TryCanonicalOutcome(input, out var canonical));
        Assert.Equal(expected, canonical);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Won")]
    public void Outcome_rejects_unknown_values(string? input)
    {
        Assert.False(CrmStageRules.TryCanonicalOutcome(input, out _));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Outcome_change_is_blocked_only_when_changed_and_in_use(bool outcomeChanged, bool potentialsInStage, bool blocked) =>
        Assert.Equal(blocked, CrmStageRules.OutcomeChangeBlocked(outcomeChanged, potentialsInStage));

    [Fact]
    public void Expected_revenue_rounds_half_away_from_zero()
    {
        Assert.Equal(5.01m, CrmStageRules.ExpectedRevenue(10.01m, 50));
        Assert.Equal(0.01m, CrmStageRules.ExpectedRevenue(0.01m, 50));
        Assert.Equal(0m, CrmStageRules.ExpectedRevenue(null, 50));
    }

    [Fact]
    public void Closing_date_prefers_actual()
    {
        var actual = new DateTime(2026, 3, 1);
        var forecast = new DateTime(2026, 4, 1);
        Assert.Equal(actual, CrmStageRules.ClosingDate(actual, forecast));
        Assert.Equal(forecast, CrmStageRules.ClosingDate(null, forecast));
    }

    [Fact]
    public void Actual_close_fills_today_only_when_the_stage_becomes_closed()
    {
        var today = new DateTime(2026, 5, 2);
        Assert.Equal(today, CrmStageRules.ResolveActualClose(true, CrmStageRules.ClosedWon, null, today));
        Assert.Equal(today, CrmStageRules.ResolveActualClose(true, CrmStageRules.ClosedLost, null, today));
        Assert.Null(CrmStageRules.ResolveActualClose(true, CrmStageRules.Open, null, today));
        Assert.Null(CrmStageRules.ResolveActualClose(false, CrmStageRules.ClosedWon, null, today));
        var kept = new DateTime(2026, 1, 9);
        Assert.Equal(kept, CrmStageRules.ResolveActualClose(true, CrmStageRules.ClosedWon, kept, today));
        Assert.Null(CrmStageRules.ResolveActualClose(true, CrmStageRules.Open, null, today));
    }

    [Fact]
    public void An_open_stage_never_keeps_an_actual_close_date()
    {
        var today = new DateTime(2026, 5, 2);
        var old = new DateTime(2026, 1, 9);
        // Reopened from the form: the old closing date goes.
        Assert.Null(CrmStageRules.ResolveActualClose(true, CrmStageRules.Open, old, today));
        // A date typed on an open potential is dropped too.
        Assert.Null(CrmStageRules.ResolveActualClose(false, CrmStageRules.Open, old, today));
        // A closed potential saved without a stage change keeps its date.
        Assert.Equal(old, CrmStageRules.ResolveActualClose(false, CrmStageRules.ClosedLost, old, today));
    }

    [Fact]
    public void Seed_stages_keep_lead_and_qualified_and_have_no_second_qualification()
    {
        Assert.Equal(7, CrmStageRules.Seeds.Length);
        Assert.Contains(CrmStageRules.Seeds, stage => stage.Name == "Lead" && stage.DefaultProbability == 5);
        Assert.Contains(CrmStageRules.Seeds, stage => stage.Name == "Qualified" && stage.DefaultProbability == 10);
        Assert.DoesNotContain(CrmStageRules.Seeds, stage => stage.Name == "Qualification");
        Assert.Contains(CrmStageRules.Seeds, stage => stage.Name == "Closed Won" && stage.Outcome == CrmStageRules.ClosedWon);
        Assert.Contains(CrmStageRules.Seeds, stage => stage.Name == "Closed Lost" && stage.Outcome == CrmStageRules.ClosedLost);
    }

    [Fact]
    public void Relationship_types_parse_the_seed_and_keep_decision_maker()
    {
        var types = CrmRelationshipTypeRules.Parse(null);
        Assert.Contains(types, type => type.Name == CrmRelationshipTypeRules.DecisionMaker);
        Assert.Equal(3, types.Count);

        var error = CrmRelationshipTypeRules.ValidateUpdate(
            types.Where(type => type.Name != CrmRelationshipTypeRules.DecisionMaker).ToList(),
            new Dictionary<string, int>());
        Assert.Contains(CrmRelationshipTypeRules.DecisionMaker, error);
    }

    [Fact]
    public void Relationship_type_in_use_cannot_be_removed()
    {
        var types = CrmRelationshipTypeRules.Parse(CrmRelationshipTypeRules.DefaultJson)
            .Where(type => type.Name != "Assessor")
            .ToList();
        var error = CrmRelationshipTypeRules.ValidateUpdate(
            types,
            new Dictionary<string, int> { ["Assessor"] = 2 });
        Assert.Contains("Assessor", error);
        Assert.Contains("2", error);
    }

    [Fact]
    public void Blank_relationship_type_canonical_is_null()
    {
        var types = CrmRelationshipTypeRules.Defaults;
        Assert.Null(CrmRelationshipTypeRules.Canonical("  ", types));
        Assert.Equal(CrmRelationshipTypeRules.DecisionMaker, CrmRelationshipTypeRules.Canonical("decision maker", types));
    }
}

public class CrmNotifyRecipientRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    public void Parse_returns_nobody_when_unset_or_bad(string? json)
    {
        Assert.Empty(CrmNotifyRecipientRules.Parse(json));
    }

    [Fact]
    public void Serialize_trims_dedupes_and_sorts()
    {
        var json = CrmNotifyRecipientRules.Serialize(["b", " a ", "b", "", null]);
        Assert.Equal("[\"a\",\"b\"]", json);
        Assert.Equal(["a", "b"], CrmNotifyRecipientRules.Parse(json));
    }
}

public class CrmNextActionRulesTests
{
    private static readonly DateTime Today = new(2026, 11, 11);

    [Fact]
    public void Past_due_on_open_potential_is_overdue() =>
        Assert.True(CrmNextActionRules.IsOverdue(Today.AddDays(-1), CrmStageRules.Open, Today));

    [Fact]
    public void Due_today_is_not_overdue() =>
        Assert.False(CrmNextActionRules.IsOverdue(Today, CrmStageRules.Open, Today));

    [Fact]
    public void No_due_date_is_not_overdue() =>
        Assert.False(CrmNextActionRules.IsOverdue(null, CrmStageRules.Open, Today));

    [Theory]
    [InlineData(CrmStageRules.ClosedWon)]
    [InlineData(CrmStageRules.ClosedLost)]
    public void Closed_potential_is_never_overdue(string outcome) =>
        Assert.False(CrmNextActionRules.IsOverdue(Today.AddDays(-30), outcome, Today));
}

public class CrmStaleRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Open_potential_with_old_activity_is_stale() =>
        Assert.True(CrmStaleRules.IsStale(Now.AddDays(-15), CrmStageRules.Open, Now));

    [Fact]
    public void Activity_inside_the_window_is_not_stale() =>
        Assert.False(CrmStaleRules.IsStale(Now.AddDays(-13), CrmStageRules.Open, Now));

    [Fact]
    public void Activity_exactly_at_the_limit_is_not_stale() =>
        Assert.False(CrmStaleRules.IsStale(Now.AddDays(-CrmStaleRules.DefaultDays), CrmStageRules.Open, Now));

    [Theory]
    [InlineData(CrmStageRules.ClosedWon)]
    [InlineData(CrmStageRules.ClosedLost)]
    public void Closed_potential_is_never_stale(string outcome) =>
        Assert.False(CrmStaleRules.IsStale(Now.AddDays(-90), outcome, Now));

    [Fact]
    public void Unknown_activity_is_not_stale() =>
        Assert.False(CrmStaleRules.IsStale(null, CrmStageRules.Open, Now));

    [Fact]
    public void Last_activity_is_the_newest_time_and_ignores_nulls()
    {
        var newest = Now.AddDays(-2);
        Assert.Equal(newest, CrmStaleRules.LastActivity(Now.AddDays(-30), null, newest, Now.AddDays(-5)));
    }

    [Fact]
    public void Last_activity_is_null_when_no_times() =>
        Assert.Null(CrmStaleRules.LastActivity(null, null));
}

public class CrmPickListRulesTests
{
    private static readonly IReadOnlyList<string> Reasons = ["Price", "No budget"];
    private static readonly IReadOnlyDictionary<string, int> NoUsage = new Dictionary<string, int>();

    [Fact]
    public void Blank_or_broken_json_falls_back_to_defaults()
    {
        Assert.Equal(CrmPickListRules.DefaultSources, CrmPickListRules.Parse(null, CrmPickListRules.DefaultSources));
        Assert.Equal(CrmPickListRules.DefaultSources, CrmPickListRules.Parse("not json", CrmPickListRules.DefaultSources));
        Assert.Equal(CrmPickListRules.DefaultSources, CrmPickListRules.Parse("[]", CrmPickListRules.DefaultSources));
    }

    [Fact]
    public void Parse_trims_and_drops_blank_and_duplicate_names()
    {
        var parsed = CrmPickListRules.Parse("""[" Price ","","price","No budget"]""", CrmPickListRules.DefaultLostReasons);
        Assert.Equal(["Price", "No budget"], parsed);
    }

    [Fact]
    public void Serialize_then_Parse_round_trips()
    {
        var json = CrmPickListRules.Serialize(Reasons);
        Assert.Equal(Reasons, CrmPickListRules.Parse(json, CrmPickListRules.DefaultLostReasons));
    }

    [Fact]
    public void Canonical_returns_stored_spelling_or_null()
    {
        Assert.Equal("Price", CrmPickListRules.Canonical(" price ", Reasons));
        Assert.Null(CrmPickListRules.Canonical("Other", Reasons));
        Assert.Null(CrmPickListRules.Canonical("  ", Reasons));
    }

    [Fact]
    public void Update_needs_at_least_one_name() =>
        Assert.NotNull(CrmPickListRules.ValidateUpdate("source", [], NoUsage));

    [Fact]
    public void Update_rejects_blank_long_and_duplicate_names()
    {
        Assert.NotNull(CrmPickListRules.ValidateUpdate("source", ["A", " "], NoUsage));
        Assert.NotNull(CrmPickListRules.ValidateUpdate("source", [new string('x', CrmPickListRules.ItemMaxLength + 1)], NoUsage));
        Assert.NotNull(CrmPickListRules.ValidateUpdate("source", ["Web", "web"], NoUsage));
        Assert.Null(CrmPickListRules.ValidateUpdate("source", ["Web", "Referral"], NoUsage));
    }

    [Fact]
    public void Update_blocks_removing_a_name_in_use()
    {
        var usage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Price"] = 2 };
        var message = CrmPickListRules.ValidateUpdate("lost reason", ["No budget"], usage);
        Assert.NotNull(message);
        Assert.Contains("2 potentials", message);
        Assert.Null(CrmPickListRules.ValidateUpdate("lost reason", ["price", "No budget"], usage));
    }

    [Fact]
    public void Closed_lost_requires_a_listed_reason()
    {
        Assert.NotNull(CrmPickListRules.LostReasonProblem(CrmStageRules.ClosedLost, null, Reasons));
        Assert.NotNull(CrmPickListRules.LostReasonProblem(CrmStageRules.ClosedLost, "Other", Reasons));
        Assert.Null(CrmPickListRules.LostReasonProblem(CrmStageRules.ClosedLost, "price", Reasons));
    }

    [Theory]
    [InlineData(CrmStageRules.Open)]
    [InlineData(CrmStageRules.ClosedWon)]
    public void Other_outcomes_need_no_reason_and_keep_none(string outcome)
    {
        Assert.Null(CrmPickListRules.LostReasonProblem(outcome, null, Reasons));
        Assert.Null(CrmPickListRules.ResolveLostReason(outcome, "Price", Reasons));
    }

    [Fact]
    public void Lost_potential_stores_the_canonical_reason() =>
        Assert.Equal("Price", CrmPickListRules.ResolveLostReason(CrmStageRules.ClosedLost, " price", Reasons));

    [Fact]
    public void Source_is_optional_but_must_be_listed()
    {
        Assert.Null(CrmPickListRules.SourceProblem(null, CrmPickListRules.DefaultSources));
        Assert.Null(CrmPickListRules.SourceProblem("referral", CrmPickListRules.DefaultSources));
        Assert.NotNull(CrmPickListRules.SourceProblem("Billboard", CrmPickListRules.DefaultSources));
    }
}
