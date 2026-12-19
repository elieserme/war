using System.Globalization;
using System.Text;

namespace Decisao.Nfce;

public static class A4Document
{
    public static byte[] Report(string title, IEnumerable<string> lines)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        var page = new StringBuilder();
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
        return Pdf(page.ToString());
    }

    // One A4 page, standard PDF fonts and ASCII-only stream.
    internal static byte[] Pdf(string stream)
    {
        var objects=new[] {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R /F2 5 0 R /F3 6 0 R >> >> /Contents 7 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>",
            FormattableString.Invariant($"<< /Length {stream.Length} >>\nstream\n{stream}endstream") };
        var pdf=new StringBuilder("%PDF-1.4\n");
        var table=new StringBuilder("xref\n0 8\n0000000000 65535 f \n");
        for(int i=0;i<objects.Length;i++)
        {
            table.Append(FormattableString.Invariant($"{pdf.Length:D10} 00000 n \n"));
            pdf.Append(FormattableString.Invariant($"{i+1} 0 obj\n{objects[i]}\nendobj\n"));
        }
        var offset=pdf.Length;
        pdf.Append(table).Append(FormattableString.Invariant($"trailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n{offset}\n%%EOF\n"));
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
