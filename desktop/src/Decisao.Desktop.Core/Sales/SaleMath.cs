using System.Text;

namespace Decisao.Desktop.Core.Sales;

/// <summary>A line of a sale for the totals: quantity in 1/10000, price in cents, discount in 1/100 of a point.</summary>
public readonly record struct LineValues(long Quantity, long UnitPrice, long DiscountPercent);

public readonly record struct LineTotal(long Gross, long Discount, long Total);

public enum GeneralDiscount { Amount, Percent }

public sealed record Totals(IReadOnlyList<LineTotal> Lines, long Subtotal, long Discount, long General, long Total);

/// <summary>
/// The money of a sale as the API computes it (docs/04 §11.1), in whole numbers so no float error
/// creeps in: money in cents, quantities in ten-thousandths, percents in hundredths. The rounding is
/// HALF_UP, as the API and the computeTotals of the frontend do, and the tests use their examples.
/// </summary>
public static class SaleMath
{
    /// <summary>A / B rounded HALF_UP (B &gt; 0).</summary>
    public static long RoundDiv(long a, long b) =>
        a >= 0 ? (a * 2 + b) / (b * 2) : -((-a * 2 + b) / (b * 2));

    /// <summary>"12,34", "12.34", "R$ 1.234,56" → cents; "" → 0. FormatException on anything else.</summary>
    public static long ParseMoney(string? text) => ParseScaled(text, 2);

    /// <summary>"1,5" or "1.5" → 15000.</summary>
    public static long ParseQuantity(string? text) => ParseScaled(text, 4);

    public static long ParsePercent(string? text) => ParseScaled(text, 2);

    public static bool TryParseMoney(string? text, out long value) => TryParse(text, 2, out value);

    public static bool TryParseQuantity(string? text, out long value) => TryParse(text, 4, out value);

    public static bool TryParsePercent(string? text, out long value) => TryParse(text, 2, out value);

    static bool TryParse(string? text, int places, out long value)
    {
        try
        {
            value = ParseScaled(text, places);
            return true;
        }
        catch (FormatException)
        {
            value = 0;
            return false;
        }
        catch (OverflowException)
        {
            value = 0;
            return false;
        }
    }

    /// <summary>The digits of a decimal number written either way, scaled to <paramref name="places"/> decimals.</summary>
    static long ParseScaled(string? text, int places)
    {
        text ??= "";
        var s = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c) || c is ',' or '.' or '-')
                s.Append(c);
            else if (c is not (' ' or 'R' or '$' or '%' or ' '))
                throw new FormatException($"Número inválido: {text}");
        }
        var digits = s.ToString();
        if (digits.Length == 0)
            return 0;
        var negative = digits[0] == '-';
        if (negative)
            digits = digits[1..];
        if (digits.Contains('-'))
            throw new FormatException($"Número inválido: {text}");
        // The last separator is the decimal one when both appear ("1.234,56", "1,234.56")
        var lastComma = digits.LastIndexOf(',');
        var lastDot = digits.LastIndexOf('.');
        var sep = Math.Max(lastComma, lastDot);
        // Only one kind and more than one of it ("1.234.567"): thousands, not decimals
        if (sep >= 0 && (lastComma < 0 || lastDot < 0) && digits.Count(c => c == digits[sep]) > 1)
            sep = -1;
        string whole, fraction;
        if (sep >= 0)
        {
            whole = digits[..sep];
            fraction = digits[(sep + 1)..];
        }
        else
        {
            whole = digits;
            fraction = "";
        }
        whole = whole.Replace(".", "").Replace(",", "");
        if (fraction.Contains('.') || fraction.Contains(','))
            throw new FormatException($"Número inválido: {text}");
        if (whole.Length == 0)
            whole = "0";
        var result = long.Parse(whole, System.Globalization.CultureInfo.InvariantCulture);
        for (var i = 0; i < places; i++)
        {
            result = checked(result * 10);
            if (i < fraction.Length)
                result += fraction[i] - '0';
        }
        // HALF_UP on the digit after the last place
        if (fraction.Length > places && fraction[places] >= '5')
            result++;
        return negative ? -result : result;
    }

    static string ScaledText(long value, int places, char sep)
    {
        var digits = Math.Abs(value).ToString(System.Globalization.CultureInfo.InvariantCulture);
        while (digits.Length <= places)
            digits = "0" + digits;
        var text = digits[..^places] + sep + digits[^places..];
        return value < 0 ? "-" + text : text;
    }

    /// <summary>As the API takes and answers it: "12.34".</summary>
    public static string MoneyText(long value) => ScaledText(value, 2, '.');

    /// <summary>"1.5000".</summary>
    public static string QuantityText(long value) => ScaledText(value, 4, '.');

    /// <summary>"12.50".</summary>
    public static string PercentText(long value) => ScaledText(value, 2, '.');

    static string Thousands(string whole)
    {
        var result = new StringBuilder();
        for (var i = 0; i < whole.Length; i++)
        {
            if (i > 0 && (whole.Length - i) % 3 == 0)
                result.Append('.');
            result.Append(whole[i]);
        }
        return result.ToString();
    }

    /// <summary>For the screen and the receipt: "R$ 1.234,56" (or "1.234,56" without the symbol).</summary>
    public static string FormatMoney(long value, bool symbol = true)
    {
        var text = ScaledText(Math.Abs(value), 2, ',');
        text = Thousands(text[..^3]) + text[^3..];
        if (symbol)
            text = "R$ " + text;
        return value < 0 ? "-" + text : text;
    }

    /// <summary>Without the zeros at the end of the decimals ("1,5", "2").</summary>
    static string Trimmed(long value, int places) => ScaledText(value, places, ',').TrimEnd('0').TrimEnd(',');

    public static string FormatQuantity(long value) => Trimmed(value, 4);

    public static string FormatPercent(long value) => Trimmed(value, 2) + "%";

    public static Totals ComputeTotals(IReadOnlyList<LineValues> lines, GeneralDiscount mode, long general,
        long freight = 0, long other = 0)
    {
        var totals = new LineTotal[lines.Count];
        long subtotal = 0, linesDiscount = 0, linesTotal = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var gross = RoundDiv(lines[i].Quantity * lines[i].UnitPrice, 10000);
            var discount = RoundDiv(gross * lines[i].DiscountPercent, 10000);
            totals[i] = new LineTotal(gross, discount, gross - discount);
            subtotal += gross;
            linesDiscount += discount;
            linesTotal += gross - discount;
        }
        var generalAmount = mode == GeneralDiscount.Percent ? RoundDiv(linesTotal * general, 10000) : general;
        var allDiscount = linesDiscount + generalAmount;
        return new Totals(totals, subtotal, allDiscount, generalAmount, subtotal - allDiscount + freight + other);
    }

    /// <summary>The discount over the gross, in hundredths of a point (approval above 10%).</summary>
    public static long DiscountPercentOf(Totals totals) =>
        totals.Subtotal == 0 ? 0 : RoundDiv(totals.Discount * 10000, totals.Subtotal);
}
