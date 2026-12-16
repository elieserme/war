using System.Globalization;
using Decisao.Core.Api.Features.Fiscal;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Decisao.Core.Api.Features.Reports;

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

    public static byte[] RenderTabularReport(ReportDataResponse report, bool landscape)
    {
        EnsureFontResolver();

        using var document = new PdfDocument();
        document.Info.Title = report.Title;
        document.Info.Creator = "decisao.net Core AOT";

        var titleFont = new XFont("Sans", 13, XFontStyleEx.Bold);
        var headerFont = new XFont("Sans", 8.5, XFontStyleEx.Bold);
        var cellFont = new XFont("Sans", 8, XFontStyleEx.Regular);

        const double margin = 30;
        const double rowHeight = 16;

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

        double DrawHeader(XGraphics g, PdfPage p)
        {
            double yPos = margin;
            g.DrawString($"decisao.net — {report.Title}", titleFont, XBrushes.Black, new XPoint(margin, yPos + 12));
            yPos += 24;
            g.DrawRectangle(XBrushes.LightGray, margin, yPos, usableWidth, rowHeight);
            for (var c = 0; c < report.Columns.Length; c++)
                g.DrawString(report.Columns[c].Label, headerFont, XBrushes.Black, new XPoint(margin + (c * colWidth) + 3, yPos + 11));
            return yPos + rowHeight;
        }

        double y = DrawHeader(gfx, page);
        foreach (var row in report.Rows)
        {
            if (y + rowHeight > page.Height.Point - margin)
            {
                gfx.Dispose();
                page = NewPage();
                gfx = XGraphics.FromPdfPage(page);
                y = DrawHeader(gfx, page);
            }

            for (var c = 0; c < report.Columns.Length; c++)
            {
                var col = report.Columns[c];
                var text = row.TryGetValue(col.Key, out var v) ? v ?? string.Empty : string.Empty;
                if (text.Length > 32) text = text[..31] + "…";
                gfx.DrawString(text, cellFont, XBrushes.Black, new XPoint(margin + (c * colWidth) + 3, y + 11));
            }
            y += rowHeight;
        }

        if (report.Totals.Count > 0)
        {
            gfx.DrawLine(XPens.Black, margin, y + 2, page.Width.Point - margin, y + 2);
            y += 6;
            for (var c = 0; c < report.Columns.Length; c++)
            {
                var col = report.Columns[c];
                if (report.Totals.TryGetValue(col.Key, out var tot))
                    gfx.DrawString(tot, headerFont, XBrushes.Black, new XPoint(margin + (c * colWidth) + 3, y + 11));
            }
        }

        gfx.Dispose();
        using var ms = new MemoryStream();
        document.Save(ms, false);
        return ms.ToArray();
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
