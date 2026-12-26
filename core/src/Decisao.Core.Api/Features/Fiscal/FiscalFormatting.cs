using System.Globalization;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static readonly TimeSpan SaoPauloOffset = TimeSpan.FromHours(-3);

    private static DateTimeOffset StartOfSaoPauloDay(DateOnly date) =>
        new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, SaoPauloOffset).ToUniversalTime();

    private static string FormatMoney2(decimal d) =>
        Math.Round(d, 2, MidpointRounding.AwayFromZero).ToString("F2", CultureInfo.InvariantCulture);

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string? FormatInstantNullable(DateTimeOffset? dt) =>
        dt.HasValue ? FormatInstant(dt.Value) : null;

    private static string OriginBase(HttpRequest req) => $"{req.Scheme}://{req.Host}";
}
