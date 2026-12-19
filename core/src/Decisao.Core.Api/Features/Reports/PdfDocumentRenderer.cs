using System.Globalization;
using System.Text;
using Decisao.Core.Api.Features.Fiscal;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Decisao.Core.Api.Features.Reports;

/// <summary>
/// pt-BR formatting helpers for report JSON, CSV, and PDF cells (matching backend Cells.cs).
/// </summary>
public static class Cells
{
    public static decimal Fix(decimal value, int places) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero) + new decimal(0, 0, 0, false, (byte)places);

    public static decimal PercentOf(decimal part, decimal whole) =>
        whole == 0m ? Fix(0m, 2) : Fix(part * 100m / whole, 2);

    public static string Day(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        string s => s,
        long l => l.ToString(CultureInfo.InvariantCulture),
        decimal d => d.ToString(CultureInfo.InvariantCulture).Replace('.', ','),
        DateOnly day => Day(day),
        DateTime at => at.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.UtcDateTime.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        Guid id => id.ToString("D"),
        bool b => b ? "Sim" : "Não",
        _ => value.ToString() ?? string.Empty
    };

    public static string Grouped(decimal value, int places, bool trim)
    {
        var rounded = Math.Round(value, places, MidpointRounding.AwayFromZero);
        var text = Math.Abs(rounded).ToString("F" + places, CultureInfo.InvariantCulture);
        var cut = text.IndexOf('.');
        var integer = cut < 0 ? text : text[..cut];
        var fraction = cut < 0 ? string.Empty : text[(cut + 1)..];
        var sb = new StringBuilder();
        if (rounded < 0m)
            sb.Append('-');
        for (var i = 0; i < integer.Length; i++)
        {
            if (i > 0 && (integer.Length - i) % 3 == 0)
                sb.Append('.');
            sb.Append(integer[i]);
        }
        if (trim)
            fraction = fraction.TrimEnd('0');
        if (fraction.Length > 0)
            sb.Append(',').Append(fraction);
        return sb.ToString();
    }

    public static string Brl(decimal value) => "R$ " + Grouped(value, 2, false);

    public static string Cnpj(string value) => value.Length != 14
        ? value
        : $"{value[..2]}.{value[2..5]}.{value[5..8]}/{value[8..12]}-{value[12..]}";

    public static string Format(decimal number, string kind) => kind switch
    {
        "money" => Brl(number),
        "percent" => Grouped(number, 2, false) + "%",
        "integer" => Grouped(number, 0, false),
        "quantity" => Grouped(number, 3, true),
        _ => Grouped(number, 3, true)
    };

    public static string FormatCell(object? value, string kind) => value switch
    {
        decimal d => Format(d, kind),
        long l => Grouped(l, 0, false),
        int i => Grouped(i, 0, false),
        string s => FormatStringCell(s, kind),
        _ => Text(value)
    };

    public static string FormatStringCell(string? raw, string kind)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        return kind switch
        {
            "money" or "percent" or "quantity" or "integer"
                when decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) => Format(d, kind),
            "date" when DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) => Day(day),
            "datetime" when DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) =>
                dt.UtcDateTime.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
            _ => raw
        };
    }

    public static string FormatCsvCell(string? raw, string kind)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        return kind switch
        {
            "money" or "percent" or "quantity" => raw.Replace('.', ','),
            "date" when DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) => Day(day),
            "datetime" when DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) =>
                dt.UtcDateTime.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
            _ => raw
        };
    }

    public static string Share(decimal part, decimal whole) =>
        (whole == 0m ? Fix(0m, 2) : PercentOf(part, whole)).ToString("F2", CultureInfo.InvariantCulture).Replace('.', ',') + "%";
}

public sealed record PdfCompanyHeader(
    string CompanyName,
    string Cnpj,
    byte[]? LogoBytes = null,
    string? EmittedBy = null);

/// <summary>
/// Pure-managed PDFsharp 6.x renderer (zero GDI+ / FastReport dependencies, Native AOT compatible).
/// </summary>
public static class PdfDocumentRenderer
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public static void EnsureFontResolver()
    {
        if (GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.FontResolver = new SystemLinuxFontResolver();
    }

    public static byte[] RenderSimpleDanfse(DanfsePreviewRequest req)
    {
        EnsureFontResolver();

        using var document = new PdfDocument();
        document.Info.Title = $"DANFSe {req.Number}";
        document.Info.Creator = "decisao.net Core AOT";

        var page = document.AddPage();
        page.Size = PdfSharp.PageSize.A4;

        using var gfx = XGraphics.FromPdfPage(page);
        var titleFont = new XFont("Sans", 16, XFontStyleEx.Bold);
        var headerFont = new XFont("Sans", 11, XFontStyleEx.Bold);
        var bodyFont = new XFont("Sans", 10, XFontStyleEx.Regular);

        double y = 40;
        gfx.DrawString("DANFSe - Documento Auxiliar da NFS-e", titleFont, XBrushes.Black, new XPoint(40, y));
        y += 28;
        gfx.DrawLine(XPens.Black, 40, y, page.Width.Point - 40, y);
        y += 24;

        gfx.DrawString($"Número da Nota: {req.Number}", headerFont, XBrushes.Black, new XPoint(40, y));
        y += 20;
        gfx.DrawString($"Prestador: {req.ProviderName} (CNPJ: {req.ProviderCnpj})", bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 18;
        gfx.DrawString($"Tomador: {req.CustomerName}", bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 24;
        gfx.DrawString("Discriminação dos Serviços:", headerFont, XBrushes.Black, new XPoint(40, y));
        y += 18;
        gfx.DrawString(req.ServiceDescription, bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 28;
        gfx.DrawString($"Valor dos Serviços: {req.Amount.ToString("C", PtBr)}", headerFont, XBrushes.Black, new XPoint(40, y));

        using var ms = new MemoryStream();
        document.Save(ms, false);
        return ms.ToArray();
    }

    public static byte[] RenderSimpleDanfe(
        string kind,
        string series,
        string number,
        string? accessKey,
        string environment,
        string status,
        string emitterName,
        string emitterCnpj,
        string customerName,
        decimal amount,
        string sourceCode)
    {
        EnsureFontResolver();

        using var document = new PdfDocument();
        var docTitle = kind == "nfce" ? "DANFE NFC-e" : "DANFE NF-e";
        document.Info.Title = $"{docTitle} {number}";
        document.Info.Creator = "decisao.net Core AOT";

        var page = document.AddPage();
        page.Size = PdfSharp.PageSize.A4;

        using var gfx = XGraphics.FromPdfPage(page);
        var titleFont = new XFont("Sans", 15, XFontStyleEx.Bold);
        var headerFont = new XFont("Sans", 11, XFontStyleEx.Bold);
        var bodyFont = new XFont("Sans", 9.5, XFontStyleEx.Regular);

        double y = 40;
        gfx.DrawString($"{docTitle} - Documento Auxiliar da Nota Fiscal Eletrônica", titleFont, XBrushes.Black, new XPoint(40, y));
        y += 26;
        gfx.DrawLine(XPens.Black, 40, y, page.Width.Point - 40, y);
        y += 22;

        if (!string.Equals(environment, "producao", StringComparison.OrdinalIgnoreCase))
        {
            gfx.DrawString("EMITIDA EM AMBIENTE DE HOMOLOGAÇÃO - SEM VALOR FISCAL", headerFont, XBrushes.DarkRed, new XPoint(40, y));
            y += 22;
        }

        gfx.DrawString($"Número: {number}   Série: {series}   Status: {status.ToUpperInvariant()}", headerFont, XBrushes.Black, new XPoint(40, y));
        y += 20;
        gfx.DrawString($"Chave de Acesso: {accessKey ?? "-"}", bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 22;
        gfx.DrawString($"Emitente: {emitterName} (CNPJ: {emitterCnpj})", bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 18;
        gfx.DrawString($"Destinatário: {customerName}", bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 18;
        gfx.DrawString($"Documento de Origem: {sourceCode}", bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 26;
        gfx.DrawString($"Valor Total da Nota: {amount.ToString("C", PtBr)}", headerFont, XBrushes.Black, new XPoint(40, y));

        using var ms = new MemoryStream();
        document.Save(ms, false);
        return ms.ToArray();
    }

    public static byte[] RenderTabularReport(ReportDataResponse report, bool landscape, PdfCompanyHeader? company = null)
    {
        EnsureFontResolver();

        using var document = new PdfDocument();
        document.Info.Title = report.Title;
        document.Info.Creator = "decisao.net Core AOT";

        var companyFont = new XFont("Sans", 11, XFontStyleEx.Bold);
        var titleFont = new XFont("Sans", 13, XFontStyleEx.Bold);
        var metaFont = new XFont("Sans", 8, XFontStyleEx.Regular);
        var headerFont = new XFont("Sans", 8, XFontStyleEx.Bold);
        var cellFont = new XFont("Sans", 7.5, XFontStyleEx.Regular);
        var noteFont = new XFont("Sans", 8.5, XFontStyleEx.Regular);

        const double margin = 30;
        const double footerHeight = 24;
        const double rowHeight = 15;

        XImage? logoImage = null;
        MemoryStream? logoStream = null;
        if (company?.LogoBytes is { Length: > 0 } logoBytes)
        {
            try
            {
                logoStream = new MemoryStream(logoBytes);
                logoImage = XImage.FromStream(logoStream);
            }
            catch
            {
                logoImage?.Dispose();
                logoStream?.Dispose();
                logoImage = null;
                logoStream = null;
            }
        }

        try
        {
            PdfPage NewPage()
            {
                var p = document.AddPage();
                p.Size = PdfSharp.PageSize.A4;
                p.Orientation = landscape ? PdfSharp.PageOrientation.Landscape : PdfSharp.PageOrientation.Portrait;
                return p;
            }

            var page = NewPage();
            var gfx = XGraphics.FromPdfPage(page);
            double usableWidth = page.Width.Point - (margin * 2);
            double colWidth = report.Columns.Length > 0 ? usableWidth / report.Columns.Length : usableWidth;

            double DrawHeader(XGraphics g, PdfPage p, bool firstPage)
            {
                double yPos = margin;
                double textX = margin;

                if (firstPage && logoImage is not null)
                {
                    const double maxH = 30;
                    var ratio = logoImage.PixelHeight > 0 ? (double)logoImage.PixelWidth / logoImage.PixelHeight : 1.0;
                    var drawW = Math.Min(maxH * ratio, 90);
                    g.DrawImage(logoImage, margin, yPos, drawW, maxH);
                    textX = margin + drawW + 10;
                }

                if (company is not null)
                {
                    var companyLine = string.IsNullOrWhiteSpace(company.Cnpj)
                        ? company.CompanyName
                        : $"{company.CompanyName} — CNPJ {Cells.Cnpj(company.Cnpj)}";
                    g.DrawString(companyLine, companyFont, XBrushes.Black, new XPoint(textX, yPos + 11));
                    yPos += 16;
                }

                g.DrawString(report.Title, titleFont, XBrushes.Black, new XPoint(textX, yPos + 12));
                yPos += 20;

                if (firstPage && logoImage is not null && yPos < margin + 34)
                    yPos = margin + 34;

                if (firstPage && report.Filters.Length > 0)
                {
                    var filterText = string.Join("  ·  ", report.Filters);
                    g.DrawString(filterText, metaFont, XBrushes.DarkSlateGray, new XPoint(margin, yPos + 9));
                    yPos += 14;
                }

                g.DrawRectangle(XBrushes.LightGray, margin, yPos, usableWidth, rowHeight);
                for (var c = 0; c < report.Columns.Length; c++)
                    g.DrawString(report.Columns[c].Label, headerFont, XBrushes.Black, new XPoint(margin + (c * colWidth) + 3, yPos + 10));
                return yPos + rowHeight;
            }

            double y = DrawHeader(gfx, page, firstPage: true);

            if (report.Rows.Length == 0)
            {
                y += 10;
                gfx.DrawString("Nenhum registro encontrado para os filtros informados.", noteFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 10));
                y += 18;
            }
            else
            {
                foreach (var row in report.Rows)
                {
                    if (y + rowHeight > page.Height.Point - margin - footerHeight)
                    {
                        gfx.Dispose();
                        page = NewPage();
                        gfx = XGraphics.FromPdfPage(page);
                        y = DrawHeader(gfx, page, firstPage: false);
                    }

                    for (var c = 0; c < report.Columns.Length; c++)
                    {
                        var col = report.Columns[c];
                        var raw = row.TryGetValue(col.Key, out var v) ? v : null;
                        var text = Cells.FormatStringCell(raw, col.Kind);
                        if (text.Length > 34) text = text[..33] + "…";
                        gfx.DrawString(text, cellFont, XBrushes.Black, new XPoint(margin + (c * colWidth) + 3, y + 10));
                    }
                    y += rowHeight;
                }
            }

            if (report.Totals.Count > 0 && report.Rows.Length > 0)
            {
                if (y + rowHeight + 8 > page.Height.Point - margin - footerHeight)
                {
                    gfx.Dispose();
                    page = NewPage();
                    gfx = XGraphics.FromPdfPage(page);
                    y = DrawHeader(gfx, page, firstPage: false);
                }

                gfx.DrawLine(XPens.Black, margin, y + 2, page.Width.Point - margin, y + 2);
                y += 6;
                for (var c = 0; c < report.Columns.Length; c++)
                {
                    var col = report.Columns[c];
                    if (report.Totals.TryGetValue(col.Key, out var tot))
                    {
                        var formatted = Cells.FormatStringCell(tot, col.Kind);
                        gfx.DrawString(formatted, headerFont, XBrushes.Black, new XPoint(margin + (c * colWidth) + 3, y + 10));
                    }
                }
                y += rowHeight;
            }

            if (report.Notes.Length > 0)
            {
                y += 8;
                foreach (var note in report.Notes)
                {
                    if (y + 14 > page.Height.Point - margin - footerHeight)
                    {
                        gfx.Dispose();
                        page = NewPage();
                        gfx = XGraphics.FromPdfPage(page);
                        y = margin;
                    }
                    gfx.DrawString(note, noteFont, XBrushes.Black, new XPoint(margin, y + 10));
                    y += 14;
                }
            }

            gfx.Dispose();

            // Stamp page numbers on every page
            var totalPages = document.PageCount;
            var emittedAt = DateTime.UtcNow.AddHours(-3).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
            for (var i = 0; i < totalPages; i++)
            {
                var p = document.Pages[i];
                using var fg = XGraphics.FromPdfPage(p);
                var footerY = p.Height.Point - margin + 2;
                var leftText = string.IsNullOrWhiteSpace(company?.EmittedBy)
                    ? $"Emitido em {emittedAt}"
                    : $"Emitido em {emittedAt} por {company.EmittedBy}";
                fg.DrawLine(XPens.LightGray, margin, footerY - 6, p.Width.Point - margin, footerY - 6);
                fg.DrawString(leftText, metaFont, XBrushes.Gray, new XPoint(margin, footerY + 5));
                fg.DrawString($"Página {i + 1} de {totalPages}", metaFont, XBrushes.Gray,
                    new XRect(margin, footerY - 4, p.Width.Point - (margin * 2), 12), XStringFormats.TopRight);
            }

            using var ms = new MemoryStream();
            document.Save(ms, false);
            return ms.ToArray();
        }
        finally
        {
            logoImage?.Dispose();
            logoStream?.Dispose();
        }
    }

    /// <summary>
    /// Locates a standard TrueType font on Linux/macOS/Windows without System.Drawing/GDI+.
    /// </summary>
    private sealed class SystemLinuxFontResolver : IFontResolver
    {
        private static readonly string[] RegularCandidates =
        [
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            "/usr/share/fonts/truetype/freefont/FreeSans.ttf",
            "/usr/share/fonts/TTF/DejaVuSans.ttf"
        ];

        private static readonly string[] BoldCandidates =
        [
            "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf",
            "/usr/share/fonts/truetype/freefont/FreeSansBold.ttf",
            "/usr/share/fonts/TTF/DejaVuSans-Bold.ttf"
        ];

        public byte[]? GetFont(string faceName)
        {
            var candidates = faceName.EndsWith("-Bold", StringComparison.Ordinal) ? BoldCandidates : RegularCandidates;
            foreach (var path in candidates)
            {
                if (File.Exists(path))
                    return File.ReadAllBytes(path);
            }

            foreach (var path in RegularCandidates)
            {
                if (File.Exists(path))
                    return File.ReadAllBytes(path);
            }

            return null;
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
            new(bold ? "Sans-Bold" : "Sans-Regular");
    }
}
