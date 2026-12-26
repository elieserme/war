using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesParityEndpoints
{
    [GeneratedRegex("^[0-9]{8}$")]
    private static partial Regex NcmRegex();

    [GeneratedRegex("^[0-9]{7}$")]
    private static partial Regex CestRegex();

    private static bool SameCompanyRoot(string a, string b) =>
        a.Length == 14 && b.Length == 14 ? a[..8] == b[..8] : string.Equals(a, b, StringComparison.Ordinal);

    private static decimal ParseAmount(string text) =>
        decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out var d) ? d : 0m;

    private static decimal Round(decimal d, int places) => Math.Round(d, places, MidpointRounding.AwayFromZero);

    private static string Fixed(decimal d, int places) => Round(d, places).ToString("F" + places, CultureInfo.InvariantCulture);

    private static decimal ComputeUnitCost(decimal value, decimal qty) => qty > 0m ? Round(value / qty, 4) : 0m;

    private static string? Optional(string text) => text.Trim() is { Length: > 0 } t ? t : null;

    private static string? ValidNcm(string text) => NcmRegex().IsMatch(text.Trim()) ? text.Trim() : null;

    private static string? ValidCest(string text) => CestRegex().IsMatch(text.Trim()) ? text.Trim() : null;

    private static string? ExtractDate(string text)
    {
        var t = text.Trim();
        return t.Length >= 10 && DateOnly.TryParseExact(t[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? t[..10]
            : null;
    }

    private static string LimitRunes(string text, int max)
    {
        var t = text.Trim();
        if (t.Length <= max) return t;
        var sb = new StringBuilder(max);
        var count = 0;
        foreach (var rune in t.EnumerateRunes())
        {
            if (count++ >= max) break;
            sb.Append(rune);
        }
        return sb.ToString();
    }
}
