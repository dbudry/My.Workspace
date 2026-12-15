using ClosedXML.Excel;
using My.Functions.Services;
using Xunit;

namespace My.Tests.Services;

public class ExcelExportServiceTests
{
    [Fact]
    public void Build_writes_the_headers_and_each_rows_cells()
    {
        var bytes = ExcelExportService.Build(
            "Sheet",
            ["Name", "Amount"],
            [
                new ExcelExportRow(["Sample Co", "60000"], null),
                new ExcelExportRow(["Sample Org", "135000"], null)
            ]);

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheets.First();
        Assert.Equal("Name", sheet.Cell(1, 1).GetString());
        Assert.Equal("Amount", sheet.Cell(1, 2).GetString());
        Assert.Equal("Sample Co", sheet.Cell(2, 1).GetString());
        Assert.Equal("60000", sheet.Cell(2, 2).GetString());
        Assert.Equal("Sample Org", sheet.Cell(3, 1).GetString());
    }

    [Fact]
    public void Build_fills_a_rows_cells_with_its_color_when_given_one()
    {
        var bytes = ExcelExportService.Build(
            "Sheet",
            ["Name"],
            [
                new ExcelExportRow(["Red row"], "#F44336"),
                new ExcelExportRow(["No color"], null)
            ]);

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheets.First();
        Assert.Equal(XLColor.FromHtml("#F44336"), sheet.Cell(2, 1).Style.Fill.BackgroundColor);
        Assert.NotEqual(XLColor.FromHtml("#F44336"), sheet.Cell(3, 1).Style.Fill.BackgroundColor);
    }
}
