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
                AccountName = "Sample Org - Planning",
                StageName = "Proposal",
                StageOutcome = CrmStageRules.Open,
                Probability = 50,
                Amount = 1234.5m,
                ExpectedRevenue = 617.25m,
                NextAction = "Call",
                NextActionDue = new DateTime(2026, 11, 1),
                ExpectedCloseDate = new DateTime(2026, 12, 15),
                LastActivityAt = Now.AddDays(-30)
            }
        };

        var lines = CrmCsvRules.Build(items, Today, Now, _ => 14).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Potential,Account,Contact,Owner,Stage,Probability %,Deal Amount,Forecast Amount,", lines[0]);
        Assert.Contains("\"Sample, Inc renewal\",Sample Org - Planning,,,Proposal,50,1234.50,617.25,2026-12-15,Call,2026-11-01,Yes,Yes", lines[1]);
    }

    [Fact]
    public void The_file_name_carries_the_date() =>
        Assert.Equal("crm-potentials-2026-11-12.csv", CrmCsvRules.FileName(Today));

    [Fact]
    public void Every_row_has_as_many_cells_as_the_header()
    {
        var csv = CrmCsvRules.Build([new PotentialListItemDto { Name = "x" }], Today, Now, _ => 14);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(CrmCsvRules.Headers.Count, lines[0].Split(',').Length);
        Assert.Equal(CrmCsvRules.Headers.Count, lines[1].Split(',').Length);
    }

    [Fact]
    public void ReportCells_matches_ReportHeaders_in_count_and_order()
    {
        var item = new CrmReportRowDto
        {
            PotentialId = "1",
            AccountName = "Sample Co",
            PotentialName = "[Demo] Energy audit",
            StageName = "Closed Lost",
            Status = "Lost to incumbent",
            Overdue = true,
            Stale = false
        };

        var cells = CrmCsvRules.ReportCells(item);

        Assert.Equal(CrmCsvRules.ReportHeaders.Count, cells.Length);
        Assert.Equal("Sample Co", cells[0]);
        Assert.Equal("[Demo] Energy audit", cells[1]);
        Assert.Equal("Closed Lost", cells[3]);
        Assert.Equal("Yes", cells[9]);
        Assert.Equal("No", cells[10]);
    }

    /// <summary>The server's Excel/PDF report export reuses these same cells — see <c>CrmReportExportServiceTests</c>.</summary>
    [Fact]
    public void BuildReport_uses_ReportCells_for_every_row()
    {
        var items = new[] { new CrmReportRowDto { PotentialId = "1", AccountName = "Sample Co", PotentialName = "Energy audit" } };

        var lines = CrmCsvRules.BuildReport(items).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(string.Join(",", CrmCsvRules.ReportHeaders), lines[0]);
        Assert.Equal(string.Join(",", CrmCsvRules.ReportCells(items[0])), lines[1]);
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
