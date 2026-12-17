using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmListFilterTests
{
    private static Dictionary<string, string?> Query(CrmListFilter filter) =>
        filter.ToQuery().Where(pair => !string.IsNullOrEmpty(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value);

    private static CrmListFilter RoundTrip(CrmListFilter filter)
    {
        var query = Query(filter);
        return CrmListFilter.FromQuery(key => query.GetValueOrDefault(key));
    }

    [Fact]
    public void An_empty_filter_sends_nothing() => Assert.Empty(Query(new CrmListFilter()));

    [Fact]
    public void Lists_survive_the_trip_to_the_server()
    {
        var back = RoundTrip(new CrmListFilter
        {
            StageIds = ["s1", "s2"],
            OwnerIds = ["u1", "u2"],
            OrganizationIds = ["o1"],
            Mine = true,
            Stale = true,
            Following = true
        });

        Assert.Equal(["s1", "s2"], back.StageIds);
        Assert.Equal(["u1", "u2"], back.OwnerIds);
        Assert.Equal(["o1"], back.OrganizationIds);
        Assert.True(back.Mine);
        Assert.True(back.Stale);
        Assert.True(back.Following);
        Assert.False(back.Overdue);
    }

    [Fact]
    public void The_closing_range_travels_to_the_server_and_survives_one_open_end()
    {
        var both = RoundTrip(new CrmListFilter { ClosingFrom = new DateTime(2026, 12, 1), ClosingTo = new DateTime(2027, 1, 31) });
        Assert.Equal(new DateTime(2026, 12, 1), both.ClosingFrom);
        Assert.Equal(new DateTime(2027, 1, 31), both.ClosingTo);

        var fromOnly = RoundTrip(new CrmListFilter { ClosingFrom = new DateTime(2026, 12, 1) });
        Assert.Equal(new DateTime(2026, 12, 1), fromOnly.ClosingFrom);
        Assert.Null(fromOnly.ClosingTo);
    }

    [Fact]
    public void Narrowing_to_one_stage_keeps_the_closing_range()
    {
        var one = new CrmListFilter { ClosingFrom = new DateTime(2026, 12, 1), ClosingTo = new DateTime(2026, 12, 31) }.OnlyStage("s1");
        Assert.Equal(new DateTime(2026, 12, 1), one.ClosingFrom);
        Assert.Equal(new DateTime(2026, 12, 31), one.ClosingTo);
    }

    [Fact]
    public void A_backwards_saved_range_is_swapped_and_the_filter_carries_dates_only()
    {
        var prefs = new CrmViewPrefs { ClosingFrom = new DateTime(2027, 2, 1, 13, 0, 0), ClosingTo = new DateTime(2026, 12, 1) }.Normalize();
        var filter = prefs.ToFilter(new DateTime(2026, 12, 9));
        Assert.Equal(new DateTime(2026, 12, 1), filter.ClosingFrom);
        Assert.Equal(new DateTime(2027, 2, 1), filter.ClosingTo);
    }

    [Fact]
    public void Overdue_travels_with_the_callers_today()
    {
        var back = RoundTrip(new CrmListFilter { Overdue = true, Today = new DateTime(2026, 12, 7) });

        Assert.True(back.Overdue);
        Assert.Equal(new DateTime(2026, 12, 7), back.Today);
    }

    [Fact]
    public void One_column_filter_keeps_the_other_choices_and_pins_the_stage()
    {
        var column = new CrmListFilter { OwnerIds = ["u1"], Mine = true }.OnlyStage("s9");

        Assert.Equal(["s9"], column.StageIds);
        Assert.Equal(["u1"], column.OwnerIds);
        Assert.True(column.Mine);
    }

    [Fact]
    public void The_closing_range_is_not_saved_with_the_view()
    {
        var prefs = new CrmViewPrefs
        {
            MineOnly = true,
            ClosingFrom = new DateTime(2026, 11, 1),
            ClosingTo = new DateTime(2026, 11, 30)
        };

        var loaded = System.Text.Json.JsonSerializer.Deserialize<CrmViewPrefs>(System.Text.Json.JsonSerializer.Serialize(prefs))!;

        Assert.True(loaded.MineOnly);
        Assert.Null(loaded.ClosingFrom);
        Assert.Null(loaded.ClosingTo);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ,")]
    public void A_blank_list_means_no_limit(string? value) => Assert.Null(CrmListFilter.Split(value));

    [Fact]
    public void Splitting_trims_and_drops_repeats() =>
        Assert.Equal(["a", "b"], CrmListFilter.Split(" a, b ,a,,"));
}
