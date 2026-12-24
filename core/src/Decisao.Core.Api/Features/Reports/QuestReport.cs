using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Decisao.Core.Api.Features.Reports;

internal static class QuestReport
{
    private static readonly SemaphoreSlim Slots = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
    private const string Ink = "#183447";

    internal static void Configure(string? license, bool development)
    {
        QuestPDF.Settings.License = license switch
        {
            "Evaluation" when development => LicenseType.Evaluation,
            null or "Community" => LicenseType.Community,
            "Professional" => LicenseType.Professional,
            "Enterprise" => LicenseType.Enterprise,
            _ => throw new InvalidOperationException(
                "Set QUESTPDF_LICENSE to an eligible license. Evaluation requires Development.")
        };
        QuestPDF.Settings.UseSystemFonts = false;
    }

    internal static Task WriteAsync(Stream output, TabularReport report, byte[]? logo, CancellationToken ct) =>
        WriteAsync(output, report.Title, report.Company, (page, token) =>
        {
            page.Size(report.Landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.MarginHorizontal(13, Unit.Millimetre);
            page.MarginTop(14, Unit.Millimetre);
            page.MarginBottom(18, Unit.Millimetre);
            page.DefaultTextStyle(t => t.FontFamily("Lato").FontSize(8).FontColor(Ink));
            page.Content().Column(column =>
            {
                column.Spacing(5);
                column.Item().Row(row =>
                {
                    if (logo is { Length: > 0 })
                        row.ConstantItem(41).PaddingRight(9).Height(32).Image(logo).FitArea();
                    row.RelativeItem().Column(title =>
                    {
                        title.Item().Text(report.Company).FontColor("#116c69").FontSize(9);
                        title.Item().Text(report.Title).Bold().FontSize(15);
                    });
                });
                if (report.Filters.Length > 0)
                    column.Item().Text(string.Join("  ·  ", report.Filters));
                if (report.Rows.Length == 0)
                    column.Item().Text("Nenhum registro encontrado para os filtros informados.");
                else
                    WriteTable(column.Item(), report, token);
                foreach (var note in report.Notes)
                    column.Item().Text(note);
            });
            page.Footer().BorderTop(0.5f).BorderColor("#c5d6dc").PaddingTop(3).Row(row =>
            {
                row.RelativeItem().Text(report.Footer).FontSize(7);
                row.AutoItem().Text(t =>
                {
                    t.DefaultTextStyle(style => style.FontSize(7));
                    t.Span("Página ");
                    t.CurrentPageNumber();
                    t.Span(" de ");
                    t.TotalPages();
                });
            });
        }, ct);

    internal static Task WriteAsync(Stream output, FiscalSheet sheet, CancellationToken ct) =>
        WriteAsync(output, sheet.Title, "", (page, token) =>
        {
            page.Size(PageSizes.A4);
            page.Margin(18, Unit.Millimetre);
            page.DefaultTextStyle(t => t.FontFamily("Lato").FontSize(10));
            page.Header().BorderBottom(1).BorderColor("#116c69").PaddingBottom(6)
                .Text(sheet.Title).Bold().FontSize(15).FontColor(Ink);
            page.Content().PaddingVertical(10).Column(column =>
            {
                column.Spacing(8);
                if (sheet.Warning.Length > 0)
                    column.Item().Text(sheet.Warning).Bold().FontColor("#942f19");
                foreach (var line in sheet.Lines)
                {
                    token.ThrowIfCancellationRequested();
                    column.Item().Text(line);
                }
                column.Item().Background("#e6f3f2").Padding(9).Text(sheet.Total).Bold();
            });
            page.Footer().AlignCenter().Text(text =>
            {
                text.CurrentPageNumber();
                text.Span(" / ");
                text.TotalPages();
            });
        }, ct);

    private static async Task WriteAsync(Stream output, string title, string author,
        Action<PageDescriptor, CancellationToken> compose, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        await Slots.WaitAsync(token);
        try
        {
            // Kestrel requires asynchronous writes. Keep the synchronous renderer off the response stream.
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                BufferSize = 65536,
                Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var file = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
            Document.Create(root => root.Page(page => compose(page, token)))
                .WithMetadata(new DocumentMetadata { Title = title, Author = author })
                .GeneratePdf(file);
            token.ThrowIfCancellationRequested();
            file.Position = 0;
            await file.CopyToAsync(output, token);
        }
        finally
        {
            Slots.Release();
        }
    }

    private static void WriteTable(IContainer container, TabularReport report, CancellationToken token)
    {
        var widths = report.Labels.Select(label => Math.Clamp(label.Length, 5, 13)).ToArray();
        foreach (var row in report.Rows)
        {
            for (var i = 0; i < widths.Length; i++)
                widths[i] = Math.Max(widths[i], Math.Min(row[i].Length, report.Numeric[i] ? 18 : 24));
        }
        container.DefaultTextStyle(style => style.FontSize(widths.Length > 9 ? 6.6f : 7.5f)).Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                foreach (var width in widths)
                    columns.RelativeColumn(width);
            });
            IContainer Cell(IContainer cell, int i, string fill)
            {
                var content = cell.Background(fill).PaddingVertical(4).PaddingHorizontal(3);
                return report.Numeric[i] ? content.AlignRight() : content;
            }
            table.Header(header =>
            {
                for (var i = 0; i < widths.Length; i++)
                    Cell(header.Cell(), i, Ink).Text(report.Labels[i]).FontColor("#ffffff");
            });
            for (var r = 0; r < report.Rows.Length; r++)
            {
                token.ThrowIfCancellationRequested();
                var fill = r % 2 == 0 ? "#ffffff" : "#f0f5f7";
                for (var i = 0; i < widths.Length; i++)
                    Cell(table.Cell(), i, fill).Text(report.Rows[r][i]);
            }
            if (report.Totals.Any(value => value.Length > 0))
                for (var i = 0; i < widths.Length; i++)
                    Cell(table.Cell(), i, "#d7edea").Text(report.Totals[i]).Bold();
        });
    }
}
