using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using My.Shared.Validation;
using Xunit;

namespace My.Tests.Rules;

public class CrmCsvRulesTests
{
    private static readonly DateTime Today = new(2026, 11, 12);
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("line1\nline2", "\"line1\nline2\"")]
    public void Cells_are_quoted_only_when_needed(string? value, string expected) =>
        Assert.Equal(expected, CrmCsvRules.Escape(value));

    [Theory]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@cmd", "'@cmd")]
    public void A_cell_that_looks_like_a_formula_is_made_text(string value, string expected) =>
        Assert.Equal(expected, CrmCsvRules.Escape(value));

    [Fact]
    public void The_file_has_a_header_row_and_one_row_per_potential()
    {
        var items = new[]
        {
            new PotentialListItemDto
            {
                Name = "Sample, Inc renewal",
                OrganizationName = "Sample Org",
                StageName = "Proposal",
                StageOutcome = CrmStageRules.Open,
                Probability = 50,
                Amount = 1234.5m,
                NextAction = "Call",
                NextActionDue = new DateTime(2026, 11, 1),
                ExpectedCloseDate = new DateTime(2026, 12, 15),
                LastActivityAt = Now.AddDays(-30)
            }
        };

        var lines = CrmCsvRules.Build(items, Today, Now, 14).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Potential,Account,Contact,Owner,Stage,Probability %,Amount,", lines[0]);
        Assert.Contains("\"Sample, Inc renewal\",Sample Org,,,Proposal,50,1234.50,2026-12-15,Call,2026-11-01,Yes,Yes", lines[1]);
    }

    [Fact]
    public void The_file_name_carries_the_date() =>
        Assert.Equal("crm-potentials-2026-11-12.csv", CrmCsvRules.FileName(Today));

    [Fact]
    public void Every_row_has_as_many_cells_as_the_header()
    {
        var csv = CrmCsvRules.Build([new PotentialListItemDto { Name = "x" }], Today, Now, 14);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(CrmCsvRules.Headers.Count, lines[0].Split(',').Length);
        Assert.Equal(CrmCsvRules.Headers.Count, lines[1].Split(',').Length);
    }
}

public class CrmSectionGValidatorTests
{
    [Fact]
    public void A_next_action_can_be_blank_to_clear_it() =>
        Assert.True(new SetNextActionDtoValidator().Validate(new SetNextActionDto()).IsValid);

    [Fact]
    public void A_next_action_cannot_be_too_long() =>
        Assert.False(new SetNextActionDtoValidator().Validate(new SetNextActionDto
        {
            NextAction = new string('x', CrmNextActionRules.TextMaxLength + 1)
        }).IsValid);

    private static BulkUpdatePotentialsDto Bulk(int count = 1, string? stage = "s1", string? owner = null) => new()
    {
        PotentialIds = Enumerable.Range(0, count).Select(i => $"p{i}").ToList(),
        CrmStageId = stage,
        OwnerUserId = owner
    };

    [Fact]
    public void A_bulk_update_needs_a_stage_or_an_owner()
    {
        var validator = new BulkUpdatePotentialsDtoValidator();

        Assert.True(validator.Validate(Bulk(stage: "s1")).IsValid);
        Assert.True(validator.Validate(Bulk(stage: null, owner: "u1")).IsValid);
        Assert.False(validator.Validate(Bulk(stage: null, owner: null)).IsValid);
    }

    [Fact]
    public void A_bulk_update_needs_potentials_but_not_too_many()
    {
        var validator = new BulkUpdatePotentialsDtoValidator();

        Assert.False(validator.Validate(Bulk(count: 0)).IsValid);
        Assert.True(validator.Validate(Bulk(count: BulkUpdatePotentialsDtoValidator.MaxPotentials)).IsValid);
        Assert.False(validator.Validate(Bulk(count: BulkUpdatePotentialsDtoValidator.MaxPotentials + 1)).IsValid);
    }
}
