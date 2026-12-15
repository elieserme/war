using QRCoder;

namespace Decisao.Desktop.Core.Platform;

/// <summary>The modules of a QR code (the NFC-e, docs/11 §14), with the quiet zone of 4 modules around it.</summary>
public static class QrMatrix
{
    /// <summary>[row, column], true for a dark module. Level M, as the SEFAZ recommends for the NFC-e.</summary>
    public static bool[,] Of(string text)
    {
        using var data = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var rows = data.ModuleMatrix;
        var size = rows.Count;
        var modules = new bool[size, size];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                modules[y, x] = rows[y][x];
        return modules;
    }
}
