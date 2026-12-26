using System.Globalization;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static readonly TimeSpan SaoPauloOffset = TimeSpan.FromHours(-3);

    private static decimal Round2(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);

    private static string FormatMoney2(decimal d) => Round2(d).ToString("F2", CultureInfo.InvariantCulture);

    private static string FormatDatePtBr(DateTimeOffset dt) =>
        dt.ToOffset(SaoPauloOffset).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string FormatBrl(decimal d)
    {
        var text = Round2(d).ToString("F2", CultureInfo.InvariantCulture);
        var sign = string.Empty;
        if (text.StartsWith('-'))
        {
            sign = "-";
            text = text[1..];
        }
        var whole = text[..^3];
        var cents = text[^2..];
        var groups = new List<string>();
        while (whole.Length > 3)
        {
            groups.Insert(0, whole[^3..]);
            whole = whole[..^3];
        }
        groups.Insert(0, whole);
        return sign + "R$ " + string.Join(".", groups) + "," + cents;
    }

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string? FormatInstantNullable(DateTimeOffset? dt) =>
        dt.HasValue ? FormatInstant(dt.Value) : null;
}
