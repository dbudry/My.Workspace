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
        AutoFitColumns(sheet, headers.Count, rows);

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Sizes columns from the text length of every row's values, not ClosedXML's own
    /// font-metric <c>AdjustToContents</c> (which is O(rows x columns) and too slow to run unbounded
    /// on a large export). A plain character-count max is cheap enough to scan every row, so a long
    /// value late in a large export still widens its column - unlike capping AdjustToContents to only
    /// the first N rows, which left later rows unmeasured and visually clipped.</summary>
    private static void AutoFitColumns(IXLWorksheet sheet, int columnCount, IReadOnlyList<ExcelExportRow> rows)
    {
        const double minWidth = 8;
        const double maxWidth = 60;
        const double charWidth = 1.1;

        var maxLength = new int[columnCount];
        for (var col = 0; col < columnCount; col++)
            maxLength[col] = sheet.Cell(1, col + 1).GetString().Length;

        foreach (var row in rows)
            for (var col = 0; col < row.Values.Count && col < columnCount; col++)
                maxLength[col] = Math.Max(maxLength[col], row.Values[col]?.Length ?? 0);

        for (var col = 0; col < columnCount; col++)
            sheet.Column(col + 1).Width = Math.Clamp(maxLength[col] * charWidth + 2, minWidth, maxWidth);
    }
}

/// <summary>One row for <see cref="ExcelExportService.Build"/>: its cell text and an optional fill color.</summary>
public sealed record ExcelExportRow(IReadOnlyList<string?> Values, string? ColorHex);
