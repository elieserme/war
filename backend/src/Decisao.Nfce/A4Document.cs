using System.Globalization;
using System.Text;

namespace Decisao.Nfce;

public static class A4Document
{
    /// <summary>Builds a printable A4 report from the supplied rows.</summary>
    public static byte[] Report(string title, IEnumerable<string> lines) => Pdf(Page(title,lines));

    /// <summary>Renders the caller's pre-paginated lines as one printable report.</summary>
    public static byte[] ReportPages(string title, IReadOnlyList<string[]> pages)
    {
        if (pages.Count == 0) throw new ArgumentException("Empty report",nameof(pages));
        return PdfPages(pages.Select((lines,i) => Page($"{title}   /   {i+1} de {pages.Count}",lines)).ToArray());
    }

    /// <summary>Renders an individual report page.</summary>
    private static string Page(string title, IEnumerable<string> lines)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        var page = new StringBuilder();
        // Places text using the page's coordinate system and font.
        void Text(string value, int y, int size, string font)
        {
            var hex = Convert.ToHexString(encoding.GetBytes(value));
            page.Append(FormattableString.Invariant($"BT /{font} {size} Tf 34 {y} Td <{hex}> Tj ET\n"));
        }
        page.Append("0.05 0.20 0.30 rg 0 770 595 72 re f 1 1 1 rg\n");
        Text(title,798,17,"F2");
        page.Append("0.05 0.20 0.30 rg\n");
        var y = 745;
        foreach (var line in lines)
        {
            if (y < 54) throw new InvalidDataException("Report exceeds one page");
            Text(line,y,9,"F3");
            y -= 14;
        }
        Text("Simulação interna   /   Sem valor fiscal",29,10,"F2");
        return page.ToString();
    }

    /// <summary>Produces a PDF from the supplied report content.</summary>
    internal static byte[] Pdf(string stream) => PdfPages([stream]);

    /// <summary>Combines rendered pages into a single PDF.</summary>
    private static byte[] PdfPages(string[] streams)
    {
        var kids = string.Join(" ",Enumerable.Range(0,streams.Length).Select(i => $"{6+2*i} 0 R"));
        var objects = new List<string> {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {streams.Length} /Kids [{kids}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>" };
        foreach (var stream in streams)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >> >> /Contents {objects.Count+2} 0 R >>");
            objects.Add(FormattableString.Invariant($"<< /Length {stream.Length} >>\nstream\n{stream}endstream"));
        }
        var pdf=new StringBuilder("%PDF-1.4\n");
        var table=new StringBuilder( $"xref\n0 {objects.Count+1}\n0000000000 65535 f \n");
        for(int i=0;i<objects.Count;i++)
        {
            table.Append(FormattableString.Invariant($"{pdf.Length:D10} 00000 n \n"));
            pdf.Append(FormattableString.Invariant($"{i+1} 0 obj\n{objects[i]}\nendobj\n"));
        }
        var offset=pdf.Length;
        pdf.Append(table).Append(FormattableString.Invariant($"trailer\n<< /Size {objects.Count+1} /Root 1 0 R >>\nstartxref\n{offset}\n%%EOF\n"));
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
