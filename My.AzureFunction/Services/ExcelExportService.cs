using ClosedXML.Excel;

namespace My.Functions.Services;

/// <summary>
/// Builds a colored .xlsx workbook from plain rows of text. Generic and reusable: any report that
/// wants an Excel export with per-row highlighting (a CSV can't carry color) can call
/// <see cref="Build"/> with its own headers and <see cref="ExcelExportRow"/> list.
/// </summary>
public static class ExcelExportService
{
    public static byte[] Build(string sheetName, IReadOnlyList<string> headers, IReadOnlyList<ExcelExportRow> rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(sheetName);

        for (var col = 0; col < headers.Count; col++)
        {
            var cell = sheet.Cell(1, col + 1);
            cell.Value = headers[col];
            cell.Style.Font.Bold = true;
        }

        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (var col = 0; col < row.Values.Count; col++)
            {
                var cell = sheet.Cell(r + 2, col + 1);
                cell.Value = row.Values[col] ?? "";
                if (!string.IsNullOrEmpty(row.ColorHex))
                    cell.Style.Fill.BackgroundColor = XLColor.FromHtml(row.ColorHex);
            }
        }

        sheet.SheetView.FreezeRows(1);
        sheet.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }
}

/// <summary>One row for <see cref="ExcelExportService.Build"/>: its cell text and an optional fill color.</summary>
public sealed record ExcelExportRow(IReadOnlyList<string?> Values, string? ColorHex);
