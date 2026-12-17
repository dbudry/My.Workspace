using My.Shared.Dtos.Crm;
using My.Shared.Rules;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace My.Functions.Services;

/// <summary>
/// Builds the CRM Report grid as a colored Excel or PDF file (a CSV can't carry color, so the
/// manager asked for these when they want to keep the stage-color highlighting). Column order and
/// text come from <see cref="CrmCsvRules.ReportHeaders"/>/<see cref="CrmCsvRules.ReportCells"/>, the
/// same ones the CSV export uses, so all three formats always show the same columns.
/// </summary>
public static class CrmReportExportService
{
    public static byte[] BuildExcel(IReadOnlyList<CrmReportRowDto> items, bool highlightRows)
    {
        var rows = items
            .Select(item => new ExcelExportRow(
                CrmCsvRules.ReportCells(item),
                highlightRows && !string.IsNullOrEmpty(item.StageColorHex) ? CrmStageColorRules.Tint(item.StageColorHex) : null))
            .ToList();
        return ExcelExportService.Build("CRM Report", CrmCsvRules.ReportHeaders, rows);
    }

    public static byte[] BuildPdf(IReadOnlyList<CrmReportRowDto> items, bool highlightRows)
    {
        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.Letter.Landscape());
                page.Margin(22);
                page.DefaultTextStyle(x => x.FontSize(8).FontColor(Colors.Grey.Darken4));
                page.Header().Text("CRM Report").SemiBold().FontSize(13);
                page.Content().PaddingTop(8).Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        foreach (var _ in CrmCsvRules.ReportHeaders)
                            columns.RelativeColumn();
                    });

                    table.Header(header =>
                    {
                        foreach (var text in CrmCsvRules.ReportHeaders)
                            header.Cell().Element(c => HeaderCell(c, text));
                    });

                    foreach (var item in items)
                    {
                        var background = highlightRows && !string.IsNullOrEmpty(item.StageColorHex)
                            ? CrmStageColorRules.Tint(item.StageColorHex)
                            : null;
                        foreach (var text in CrmCsvRules.ReportCells(item))
                            Cell(table, text, background);
                    }
                });
                page.Footer().AlignRight().Text(text =>
                {
                    text.CurrentPageNumber();
                    text.Span(" / ");
                    text.TotalPages();
                });
            });
        }).GeneratePdf();
    }

    private static void HeaderCell(IContainer container, string text) =>
        container.Background(Colors.Grey.Lighten3).Border(0.4f).BorderColor(Colors.Grey.Medium)
            .Padding(3).AlignLeft().Text(text).SemiBold().FontSize(7);

    private static void Cell(TableDescriptor table, string? text, string? backgroundHex)
    {
        var cell = table.Cell().Border(0.4f).BorderColor(Colors.Grey.Lighten1);
        if (!string.IsNullOrEmpty(backgroundHex))
            cell = cell.Background(backgroundHex);
        cell.Padding(3).AlignLeft().Text(text ?? "").FontSize(8);
    }
}
