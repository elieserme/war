using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.Reports;

/// <summary>
/// The values of the rows and of the queries: null, string, long, decimal, DateOnly,
/// DateTime (an instant, UTC), Guid or bool; and how the JSON, the CSV and the PDF show them
/// </summary>
public static class Cells
{
    private static readonly TimeSpan SaoPaulo = TimeSpan.FromHours(-3);

    /// <summary>A number (decimal or integer), for the sums</summary>
    public static bool Number(object? value, out decimal number)
    {
        switch (value)
        {
            case decimal d:
                number = d;
                return true;
            case long l:
                number = l;
                return true;
        }
        number = 0;
        return false;
    }

    public static decimal Dec(object? value) => Number(value, out var d) ? d : 0m;

    public static long Long(object? value) => value is long l ? l : 0;

    public static Guid? Uuid(object? value) => value is Guid id ? id : null;

    public static string? Str(object? value) => value as string;

    public static string StringOr(object? value, string fallback) => value as string ?? fallback;

    /// <summary>Rounded half away from zero to exactly <paramref name="places"/> places (12.5 → "12.50")</summary>
    public static decimal Fix(decimal value, int places) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero) + new decimal(0, 0, 0, false, (byte)places);

    /// <summary>part × 100 ÷ whole, with 2 places</summary>
    public static decimal PercentOf(decimal part, decimal whole) => Fix(part * 100 / whole, 2);

    public static JsonNode? Json(object? value) => value switch
    {
        null => null,
        decimal d => JsonConventions.Plain(d),
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime at => JsonConventions.Instant(at),
        Guid id => id.ToString("D"),
        long l => l,
        bool b => b,
        string s => s,
        _ => value.ToString(),
    };

    public static string Day(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>The text of a value in the CSV: a decimal comma, dates as dd/MM/yyyy, as a spreadsheet in pt-BR opens them</summary>
    public static string Text(object? value) => value switch
    {
        null => "",
        string s => s,
        long l => l.ToString(CultureInfo.InvariantCulture),
        decimal d => JsonConventions.Plain(d).Replace('.', ','),
        DateOnly day => Day(day),
        DateTime at => (at.ToUniversalTime() + SaoPaulo).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
        Guid id => id.ToString("D"),
        bool b => b ? "Sim" : "Não",
        _ => value.ToString() ?? "",
    };

    /// <summary>1234567.891 → "1.234.567,891" with the places given (rounded half away from zero)</summary>
    public static string Grouped(decimal value, int places, bool trim)
    {
        var rounded = Math.Round(value, places, MidpointRounding.AwayFromZero);
        var text = Math.Abs(rounded).ToString("F" + places, CultureInfo.InvariantCulture);
        var cut = text.IndexOf('.');
        var integer = cut < 0 ? text : text[..cut];
        var fraction = cut < 0 ? "" : text[(cut + 1)..];
        var out_ = new StringBuilder();
        if (rounded < 0)
        {
            out_.Append('-');
        }
        for (var i = 0; i < integer.Length; i++)
        {
            if (i > 0 && (integer.Length - i) % 3 == 0)
            {
                out_.Append('.');
            }
            out_.Append(integer[i]);
        }
        if (trim)
        {
            fraction = fraction.TrimEnd('0');
        }
        if (fraction.Length > 0)
        {
            out_.Append(',').Append(fraction);
        }
        return out_.ToString();
    }

    /// <summary>R$ 1.234,56, for the lines of text of the reports</summary>
    public static string Brl(decimal value) => "R$ " + Grouped(value, 2, false);

    /// <summary>12.345.678/0001-95 (also the alphanumeric CNPJ)</summary>
    public static string Cnpj(string value) => value.Length != 14
        ? value
        : $"{value[..2]}.{value[2..5]}.{value[5..8]}/{value[8..12]}-{value[12..]}";

    /// <summary>A number in a PDF cell: R$ #,##0.00, #,##0.00%, #,##0 and #,##0.###</summary>
    public static string Format(decimal number, ColumnKind kind) => kind switch
    {
        ColumnKind.Money => Brl(number),
        ColumnKind.Percent => Grouped(number, 2, false) + "%",
        ColumnKind.Integer => Grouped(number, 0, false),
        _ => Grouped(number, 3, true),
    };

    /// <summary>The value in a PDF cell</summary>
    public static string FormatCell(object? value, ColumnKind kind) => value switch
    {
        decimal d => Format(d, kind),
        long l => Grouped(l, 0, false),
        _ => Text(value),
    };
}
