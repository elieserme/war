using System.Diagnostics;
using System.Drawing;
using System.Drawing.Printing;
using System.Runtime.Versioning;
using System.Text;

namespace Decisao.Desktop.Core.Platform;

/// <summary>
/// Prints the receipts (docs/12 §1 Impressão): plain text of 42 columns, on the printer of that name or
/// the default one of the system (""). The Avalonia app has no printing of its own. A line with
/// <see cref="Sales.Receipt.QrMarker"/> is a QR code (the NFC-e), drawn about 35 mm wide.
/// </summary>
public interface IReceiptPrinter
{
    void Print(IReadOnlyList<string> lines, string printerName);
}

public static class ReceiptPrinter
{
    public static IReceiptPrinter ForThisSystem() =>
        OperatingSystem.IsWindows() ? new WindowsReceiptPrinter() : new CupsReceiptPrinter();
}

/// <summary>Windows: the printers of Windows (GDI), in Courier New 8 pt, as the Lazarus app did.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsReceiptPrinter : IReceiptPrinter
{
    public void Print(IReadOnlyList<string> lines, string printerName)
    {
        if (PrinterSettings.InstalledPrinters.Count == 0)
            throw new InvalidOperationException("Nenhuma impressora instalada no Windows.");
        using var document = new PrintDocument { DocumentName = "Comprovante" };
        if (printerName.Length > 0)
        {
            document.PrinterSettings.PrinterName = printerName;
            if (!document.PrinterSettings.IsValid)
                throw new InvalidOperationException($"A impressora \"{printerName}\" não foi encontrada.");
        }
        // About 2 mm of margin
        document.DefaultPageSettings.Margins = new Margins(8, 8, 8, 8);
        using var font = new Font("Courier New", 8);
        var next = 0;
        document.PrintPage += (_, e) =>
        {
            var graphics = e.Graphics!;
            var height = font.GetHeight(graphics);
            // The width of the text (42 columns), where the QR code is centered: the units are 1/100 inch
            var width = graphics.MeasureString(new string('0', Sales.Receipt.Width), font).Width;
            var y = (float)e.MarginBounds.Top;
            while (next < lines.Count)
            {
                if (Sales.Receipt.QrOf(lines[next]) is { } qr)
                {
                    var modules = QrMatrix.Of(qr);
                    var size = modules.GetLength(0);
                    const float side = 138f; // 35 mm
                    if (y + side > e.MarginBounds.Bottom && y > e.MarginBounds.Top)
                        break;
                    var cell = side / size;
                    var left = e.MarginBounds.Left + Math.Max(0, (width - side) / 2);
                    for (var r = 0; r < size; r++)
                        for (var c = 0; c < size; c++)
                            if (modules[r, c])
                                graphics.FillRectangle(Brushes.Black, left + c * cell, y + r * cell, cell + 0.2f, cell + 0.2f);
                    y += side;
                    next++;
                    continue;
                }
                if (y + height > e.MarginBounds.Bottom)
                    break;
                graphics.DrawString(lines[next++], font, Brushes.Black, e.MarginBounds.Left, y);
                y += height;
            }
            e.HasMorePages = next < lines.Count;
        };
        document.Print();
    }
}

/// <summary>Linux: CUPS, the text sent to lp (the printer of that name, or the default one). A receipt with a QR
/// code goes as PostScript (<see cref="PostScriptReceipt"/>): the text alone cannot draw it.</summary>
public sealed class CupsReceiptPrinter : IReceiptPrinter
{
    public void Print(IReadOnlyList<string> lines, string printerName)
    {
        var start = new ProcessStartInfo("lp")
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        if (printerName.Length > 0)
        {
            start.ArgumentList.Add("-d");
            start.ArgumentList.Add(printerName);
        }
        start.ArgumentList.Add("-t");
        start.ArgumentList.Add("Comprovante");
        var postScript = lines.Any(l => Sales.Receipt.QrOf(l) is not null);
        if (postScript)
        {
            start.ArgumentList.Add("-o");
            start.ArgumentList.Add("document-format=application/postscript");
        }
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("O CUPS (lp) não está instalado: instale-o para imprimir.");
        }
        using (process)
        {
            if (process is null)
                throw new InvalidOperationException("O lp não abriu.");
            if (postScript)
            {
                // Latin-1 bytes: the PostScript of PostScriptReceipt has only those
                process.StandardInput.BaseStream.Write(PostScriptReceipt.Of(lines));
            }
            else
                process.StandardInput.Write(string.Join('\n', lines) + "\n");
            process.StandardInput.Close();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit(15_000);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(error.Trim().Length > 0 ? error.Trim() : "O lp recusou o comprovante.");
        }
    }
}

/// <summary>For the tests and a computer without a printer: keeps the text.</summary>
public sealed class MemoryReceiptPrinter : IReceiptPrinter
{
    public List<string> Printed { get; } = [];

    public void Print(IReadOnlyList<string> lines, string printerName) =>
        Printed.Add(new StringBuilder().AppendJoin('\n', lines).ToString());
}

/// <summary>
/// A receipt as PostScript, for CUPS when it has a QR code: one page of 80 mm wide and as tall as the
/// receipt, Courier 8 pt (42 columns in 72 mm) in Latin-1, and the QR code of 35 mm in the middle.
/// </summary>
public static class PostScriptReceipt
{
    const double Points = 72 / 25.4; // a millimeter
    const double FontSize = 8, Leading = 9.6, QrSide = 35 * Points, Margin = 4 * Points, PageWidth = 80 * Points;

    static string Text(string line)
    {
        var s = new StringBuilder("(");
        foreach (var ch in line)
        {
            if (ch is '(' or ')' or '\\')
                s.Append('\\').Append(ch);
            else if (ch < ' ')
                s.Append(' ');
            else if (ch < 128)
                s.Append(ch);
            else if (ch < 256)
                s.Append('\\').Append(Convert.ToString(ch, 8).PadLeft(3, '0'));
            else
                s.Append('?');
        }
        return s.Append(')').ToString();
    }

    static string N(double value) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    public static byte[] Of(IReadOnlyList<string> lines)
    {
        var height = Margin * 2 + lines.Sum(l => Sales.Receipt.QrOf(l) is null ? Leading : QrSide + Leading);
        var ps = new StringBuilder();
        ps.Append("%!PS-Adobe-3.0\n%%BoundingBox: 0 0 ").Append(N(Math.Ceiling(PageWidth))).Append(' ').Append(N(Math.Ceiling(height)))
            .Append("\n%%Pages: 1\n%%EndComments\n")
            .Append("<< /PageSize [").Append(N(PageWidth)).Append(' ').Append(N(height)).Append("] >> setpagedevice\n")
            // Courier with the accents of Latin-1
            .Append("/Courier findfont dup length dict begin { 1 index /FID ne { def } { pop pop } ifelse } forall ")
            .Append("/Encoding ISOLatin1Encoding def currentdict end /Courier-Latin1 exch definefont pop\n")
            .Append("/Courier-Latin1 findfont ").Append(N(FontSize)).Append(" scalefont setfont\n%%Page: 1 1\n");
        var y = height - Margin;
        var textWidth = Sales.Receipt.Width * FontSize * 0.6;
        foreach (var line in lines)
        {
            if (Sales.Receipt.QrOf(line) is { } qr)
            {
                var modules = QrMatrix.Of(qr);
                var size = modules.GetLength(0);
                var cell = QrSide / size;
                var left = Margin + Math.Max(0, (textWidth - QrSide) / 2);
                var top = y - Leading / 2;
                for (var r = 0; r < size; r++)
                    for (var c = 0; c < size; c++)
                        if (modules[r, c])
                            ps.Append(N(left + c * cell)).Append(' ').Append(N(top - (r + 1) * cell)).Append(' ')
                                .Append(N(cell + 0.05)).Append(' ').Append(N(cell + 0.05)).Append(" rectfill\n");
                y -= QrSide + Leading;
                continue;
            }
            y -= Leading;
            ps.Append(N(Margin)).Append(' ').Append(N(y + 2)).Append(" moveto ").Append(Text(line)).Append(" show\n");
        }
        ps.Append("showpage\n%%EOF\n");
        return Encoding.Latin1.GetBytes(ps.ToString());
    }
}
