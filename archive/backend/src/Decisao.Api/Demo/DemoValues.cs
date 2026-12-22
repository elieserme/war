using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace Decisao.Api.Demo;

/// <summary>The values the seed makes up: documents, prices, slugs, the category images</summary>
public static class DemoValues
{
    /// <summary>The check digits of a CNPJ base of 12 characters (alphanumeric)</summary>
    public static string Cnpj(string base12) => Common.Validation.Cnpj.WithDigits(base12.ToUpperInvariant());

    /// <summary>A GTIN-13 of restricted circulation (prefix 2): never a real product's</summary>
    public static string Gtin(string first12)
    {
        var sum = 0;
        for (var i = 0; i < first12.Length; i++)
        {
            sum += (first12[i] - '0') * (i % 2 == 1 ? 3 : 1);
        }
        return first12 + ((10 - sum % 10) % 10).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Two decimals; above 50, the price ends in ,90</summary>
    public static decimal Round(decimal value)
    {
        value = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        return value > 50 ? Math.Floor(value) + 0.90m : value;
    }

    public static string Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Lower case ASCII words joined by dots: "Clínica Bem Estar" is clinica.bem.estar</summary>
    public static string Slug(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (c < 128 && (char.IsLetterOrDigit(c) || c == ' '))
            {
                plain.Append(char.ToLowerInvariant(c));
            }
        }
        return string.Join('.', plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Not from the seeded random: the same --seed must not give the same password</summary>
    public static string RandomPassword()
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return "Demo-" + RandomNumberGenerator.GetString(alphabet, 14) + "7";
    }

    /// <summary>The 5×7 letters of the category initials</summary>
    private static byte[] Glyph(char letter) => letter switch
    {
        'A' or 'Á' => [0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'C' => [0x0F, 0x10, 0x10, 0x10, 0x10, 0x10, 0x0F],
        'F' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        'I' => [0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E],
        'O' => [0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'P' => [0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10],
        'R' => [0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11],
        'S' => [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        'T' => [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        'V' => [0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04],
        _ => [0x1F, 0x1F, 0x1F, 0x1F, 0x1F, 0x1F, 0x1F],
    };

    /// <summary>A square of the color with the white initials of the name (of its words of 3 letters or more), as PNG</summary>
    public static byte[] CategoryPng(string name, string hex)
    {
        const int size = 480, dot = 24;
        using var bitmap = new SKBitmap(size, size);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColor.Parse(hex));
        var initials = name.Split(' ').Where(w => w.Length > 2).Take(2).Select(w => char.ToUpperInvariant(w[0])).ToList();
        var width = initials.Count * 6 * dot - dot;
        int left = (size - width) / 2, top = (size - 7 * dot) / 2;
        using var white = new SKPaint { Color = SKColors.White };
        for (var n = 0; n < initials.Count; n++)
        {
            var rows = Glyph(initials[n]);
            for (var row = 0; row < rows.Length; row++)
            {
                for (var col = 0; col < 5; col++)
                {
                    if ((rows[row] & (0x10 >> col)) != 0)
                    {
                        canvas.DrawRect(left + (n * 6 + col) * dot, top + row * dot, dot, dot, white);
                    }
                }
            }
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
