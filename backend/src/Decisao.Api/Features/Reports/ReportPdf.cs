using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Palette = QuestPDF.Helpers.Colors;

namespace Decisao.Api.Features.Reports;

/// <summary>The header of a PDF: the company, its logo, the report and the filters, when and by whom</summary>
public sealed record PdfHeader(string CompanyName, string CompanyCnpj, byte[]? Logo, string Title, string Filters,
    DateTime GeneratedAt, string? GeneratedBy);

/// <summary>
/// The PDF of a report (02 §17.4), with QuestPDF: A4 in the orientation of the report; the
/// header of the company on every page; the table with its header repeated, the groups with
/// their subtotals; the totals, the notes; "Emitido em" and "Página X de Y" at the foot.
/// Text columns take twice the width of the others, whose values align to the right.
/// </summary>
public static class ReportPdf
{
    private const float Margin = 24;
    private const float Size = 8;
    private const float Padding = 3;

    static ReportPdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.EnableDetailedLayoutErrors = false;
        QuestPDF.Settings.CheckIfAllTextGlyphsAreAvailable = false;
    }

    public static byte[] Render(Report report, ReportData data, IReadOnlyList<Total> totals, PdfHeader header) =>
        Document.Create(document => document.Page(page =>
        {
            page.Size(report.Landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(Margin);
            page.PageColor(Palette.White);
            page.DefaultTextStyle(style => style.FontSize(Size).FontColor(Palette.Black));
            page.Header().Element(e => Header(e, header));
            page.Content().PaddingTop(8).Column(column =>
            {
                if (data.Columns.Count > 0)
                {
                    column.Item().Element(e => Table(e, report, data));
                }
                column.Item().PaddingTop(6).Text(text =>
                {
                    var count = totals.FirstOrDefault(t => t.Key == "count")?.Value as long? ?? 0;
                    text.Span($"Total ({count})").Bold();
                    foreach (var c in data.Columns.Where(c => c.Sum))
                    {
                        text.Span($"   ·   {c.Label}: {Cells.FormatCell(totals.FirstOrDefault(t => t.Key == c.Key)?.Value, c.Kind)}");
                    }
                });
                if (data.Rows.Count == 0)
                {
                    column.Item().PaddingTop(6).Text("Nenhum registro encontrado para os filtros informados.").Italic();
                }
                foreach (var note in data.Lines)
                {
                    column.Item().PaddingTop(2).Text(note);
                }
            });
            page.Footer().PaddingTop(4).Row(row =>
            {
                var generated = "Emitido em " + (header.GeneratedAt.AddHours(-3)).ToString("dd/MM/yyyy HH:mm");
                if (header.GeneratedBy is { } by)
                {
                    generated += " por " + by;
                }
                row.RelativeItem().Text(generated).FontColor(Palette.Grey.Darken1);
                row.AutoItem().Text(text =>
                {
                    text.Span("Página ");
                    text.CurrentPageNumber();
                    text.Span(" de ");
                    text.TotalPages();
                });
            });
        })).GeneratePdf();

    private static void Header(IContainer container, PdfHeader header) => container.Row(row =>
    {
        if (header.Logo is { } logo)
        {
            row.ConstantItem(56).Height(40).AlignCenter().AlignMiddle().Image(logo).FitArea();
            row.ConstantItem(8);
        }
        row.RelativeItem().Column(column =>
        {
            column.Item().Text(header.CompanyName).Bold().FontSize(11);
            column.Item().Text("CNPJ " + header.CompanyCnpj).FontColor(Palette.Grey.Darken1);
            column.Item().PaddingTop(4).Text(header.Title).Bold().FontSize(13);
            if (header.Filters.Length > 0)
            {
                column.Item().Text(header.Filters).FontColor(Palette.Grey.Darken2);
            }
        });
    });

    private static void Table(IContainer container, Report report, ReportData data) => container.Table(table =>
    {
        var columns = data.Columns;
        table.ColumnsDefinition(definition =>
        {
            foreach (var c in columns)
            {
                definition.RelativeColumn(c.Kind == ColumnKind.Text ? 2 : 1);
            }
        });
        table.Header(head =>
        {
            foreach (var c in columns)
            {
                Aligned(head.Cell().Background(Palette.Grey.Lighten3).Padding(Padding), c).Text(c.Label).Bold();
            }
        });
        var grouped = report.Group is not null;
        string? group = null;
        var sums = new decimal?[columns.Count];
        var hasSums = columns.Any(c => c.Sum);
        void Subtotal()
        {
            for (var i = 0; i < columns.Count; i++)
            {
                var text = sums[i] is { } sum && columns[i].Sum ? Cells.Format(sum, columns[i].Kind) : i == 0 ? "Subtotal" : "";
                Aligned(table.Cell().BorderTop(0.5f).BorderColor(Palette.Black).Padding(Padding), columns[i]).Text(text).Bold();
            }
        }
        foreach (var row in data.Rows)
        {
            if (grouped && row["group"] is string current && current != group)
            {
                if (group is not null && hasSums)
                {
                    Subtotal();
                }
                group = current;
                sums = new decimal?[columns.Count];
                table.Cell().ColumnSpan((uint)columns.Count).PaddingTop(6 + Padding).PaddingHorizontal(Padding).PaddingBottom(Padding)
                    .Text(current).Bold().FontSize(9);
            }
            for (var i = 0; i < columns.Count; i++)
            {
                var value = row[columns[i].Key];
                if (columns[i].Sum && Cells.Number(value, out var number))
                {
                    sums[i] = (sums[i] ?? 0) + number;
                }
                Aligned(table.Cell().BorderBottom(0.25f).BorderColor(Palette.Grey.Lighten2).Padding(Padding), columns[i])
                    .Text(Cells.FormatCell(value, columns[i].Kind));
            }
        }
        if (group is not null && hasSums)
        {
            Subtotal();
        }
    });

    private static IContainer Aligned(IContainer cell, Column column) =>
        column.Kind == ColumnKind.Text ? cell.AlignLeft() : cell.AlignRight();
}
