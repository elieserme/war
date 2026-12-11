using System.Diagnostics;
using System.Drawing;
using System.Drawing.Printing;
using System.Runtime.Versioning;
using System.Text;

namespace Decisao.Desktop.Core.Platform;

/// <summary>
/// Prints the receipts (docs/12 §1 Impressão): plain text of 42 columns, on the printer of that name or
/// the default one of the system (""). The Avalonia app has no printing of its own.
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
            var y = (float)e.MarginBounds.Top;
            while (next < lines.Count && y + height <= e.MarginBounds.Bottom)
            {
                graphics.DrawString(lines[next++], font, Brushes.Black, e.MarginBounds.Left, y);
                y += height;
            }
            e.HasMorePages = next < lines.Count;
        };
        document.Print();
    }
}

/// <summary>Linux: CUPS, the text sent to lp (the printer of that name, or the default one).</summary>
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
