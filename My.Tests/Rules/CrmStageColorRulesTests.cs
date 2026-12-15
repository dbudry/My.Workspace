using My.Shared.Rules;
using Xunit;

namespace My.Tests.Rules;

public class CrmStageColorRulesTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("#f44336", true)]
    [InlineData("#F44336", true)]
    [InlineData("#2196f3", true)]
    [InlineData("#000000", false)]
    [InlineData("not-a-color", false)]
    public void Only_the_fixed_palette_or_empty_is_valid(string? colorHex, bool expected) =>
        Assert.Equal(expected, CrmStageColorRules.IsValid(colorHex));

    [Fact]
    public void Resolve_falls_back_to_gray_when_no_color_is_set()
    {
        Assert.Equal(CrmStageColorRules.FallbackGray, CrmStageColorRules.Resolve(null));
        Assert.Equal(CrmStageColorRules.FallbackGray, CrmStageColorRules.Resolve(""));
    }

    [Fact]
    public void Resolve_returns_the_stored_color_when_set() =>
        Assert.Equal("#4caf50", CrmStageColorRules.Resolve("#4caf50"));

    [Fact]
    public void The_same_color_can_be_reused_by_more_than_one_stage()
    {
        Assert.True(CrmStageColorRules.IsValid("#f44336"));
        Assert.True(CrmStageColorRules.IsValid("#f44336"));
    }

    [Theory]
    [InlineData("#f44336", "#FCC7C3")]
    [InlineData("#4caf50", "#C9E7CA")]
    [InlineData("#2196f3", "#BCE0FB")]
    public void Tint_softens_the_stage_hex_toward_white_like_excels_own_cell_styles(string colorHex, string expected) =>
        Assert.Equal(expected, CrmStageColorRules.Tint(colorHex));

    [Fact]
    public void Tint_falls_back_to_a_soft_gray_when_no_color_is_set() =>
        Assert.Equal("#E2E2E2", CrmStageColorRules.Tint(null));

    [Fact]
    public void TintText_is_a_fixed_dark_color_for_contrast_against_the_pale_tint() =>
        Assert.Equal("#2a2a2a", CrmStageColorRules.TintText);
}
