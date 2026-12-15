using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmReportColumnRulesTests
{
    private static readonly string[] Known = ["a", "b", "c"];

    [Fact]
    public void NormalizeOrder_returns_the_known_keys_in_order_when_nothing_was_saved()
    {
        Assert.Equal(["a", "b", "c"], CrmReportColumnRules.NormalizeOrder(Known, null));
        Assert.Equal(["a", "b", "c"], CrmReportColumnRules.NormalizeOrder(Known, []));
    }

    [Fact]
    public void NormalizeOrder_applies_the_saved_order_when_it_matches_the_known_keys() =>
        Assert.Equal(["c", "a", "b"], CrmReportColumnRules.NormalizeOrder(Known, ["c", "a", "b"]));

    [Fact]
    public void NormalizeOrder_drops_saved_keys_that_no_longer_exist_and_appends_the_rest() =>
        Assert.Equal(["a", "c", "b"], CrmReportColumnRules.NormalizeOrder(Known, ["a", "removed", "c"]));

    [Fact]
    public void NormalizeOrder_appends_new_known_keys_not_in_the_saved_order() =>
        Assert.Equal(["b", "a", "c"], CrmReportColumnRules.NormalizeOrder(Known, ["b", "a"]));

    [Fact]
    public void NormalizeOrder_collapses_a_duplicate_key_already_in_the_saved_order() =>
        Assert.Equal(["a", "b", "c"], CrmReportColumnRules.NormalizeOrder(Known, ["a", "a", "b"]));

    [Fact]
    public void Move_swaps_with_the_neighbor_in_the_given_direction()
    {
        var order = new List<string> { "a", "b", "c" };
        CrmReportColumnRules.Move(order, "b", -1);
        Assert.Equal(["b", "a", "c"], order);

        CrmReportColumnRules.Move(order, "b", 1);
        Assert.Equal(["a", "b", "c"], order);
    }

    [Fact]
    public void Move_is_a_no_op_at_either_end()
    {
        var order = new List<string> { "a", "b", "c" };
        CrmReportColumnRules.Move(order, "a", -1);
        Assert.Equal(["a", "b", "c"], order);

        CrmReportColumnRules.Move(order, "c", 1);
        Assert.Equal(["a", "b", "c"], order);
    }

    [Fact]
    public void Move_is_a_no_op_for_an_unknown_key()
    {
        var order = new List<string> { "a", "b", "c" };
        CrmReportColumnRules.Move(order, "missing", 1);
        Assert.Equal(["a", "b", "c"], order);
    }
}
