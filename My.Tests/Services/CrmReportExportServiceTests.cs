using ClosedXML.Excel;
using My.Functions.Services;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Services;

public class CrmReportExportServiceTests
{
    private static readonly CrmReportRowDto[] Rows =
    [
        new() { PotentialId = "1", AccountName = "Sample Co", PotentialName = "[Demo] Energy audit", StageName = "Closed Lost", StageColorHex = "#f44336", Probability = 0, Amount = 60000m },
        new() { PotentialId = "2", AccountName = "Sample Org", PotentialName = "[Demo] QC upgrade", StageName = "Proposal", StageColorHex = "#2196f3", Probability = 50, Amount = 135000m }
    ];

    [Fact]
    public void BuildExcel_writes_one_row_per_item_with_the_shared_report_headers()
    {
        var bytes = CrmReportExportService.BuildExcel(Rows, highlightRows: false);

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheets.First();
        Assert.Equal("Account", sheet.Cell(1, 1).GetString());
        Assert.Equal("Sample Co", sheet.Cell(2, 1).GetString());
        Assert.Equal("Sample Org", sheet.Cell(3, 1).GetString());
        Assert.NotEqual(XLColor.FromHtml("#f44336"), sheet.Cell(2, 1).Style.Fill.BackgroundColor);
    }

    [Fact]
    public void BuildExcel_fills_each_row_with_a_softened_tint_of_its_stage_color_when_highlighting()
    {
        var bytes = CrmReportExportService.BuildExcel(Rows, highlightRows: true);

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheets.First();
        Assert.Equal(XLColor.FromHtml(CrmStageColorRules.Tint("#f44336")), sheet.Cell(2, 1).Style.Fill.BackgroundColor);
        Assert.Equal(XLColor.FromHtml(CrmStageColorRules.Tint("#2196f3")), sheet.Cell(3, 1).Style.Fill.BackgroundColor);
        // The raw palette hex itself must not be used directly — it reads too intense filled solid across a whole row.
        Assert.NotEqual(XLColor.FromHtml("#f44336"), sheet.Cell(2, 1).Style.Fill.BackgroundColor);
    }

    [Fact]
    public void BuildPdf_returns_a_pdf_document()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var bytes = CrmReportExportService.BuildPdf(Rows, highlightRows: true);

        Assert.True(bytes.Length > 0);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }
}
