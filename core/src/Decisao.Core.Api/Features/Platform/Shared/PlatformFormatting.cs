using System.Globalization;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformShared
{
    public static readonly TimeSpan SaoPauloOffset = TimeSpan.FromHours(-3);

    public static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    public static string? FormatInstant(DateTimeOffset? dt) =>
        dt.HasValue ? FormatInstant(dt.Value) : null;

    public static decimal Round2(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);

    public static string FormatMoney(decimal d) => Round2(d).ToString("F2", CultureInfo.InvariantCulture);

    public static string? FormatMoney(decimal? d) => d.HasValue ? FormatMoney(d.Value) : null;

    public static string EscapeLike(string text) =>
        "%" + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    public static DateTime SaoPauloLocal(DateTimeOffset utc) => utc.UtcDateTime + SaoPauloOffset;

    public static DateTimeOffset SaoPauloMonthStart(int year, int month) =>
        new(new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc) - SaoPauloOffset, TimeSpan.Zero);

    public static DateTimeOffset SaoPauloThisMonth()
    {
        var local = SaoPauloLocal(DateTimeOffset.UtcNow);
        return SaoPauloMonthStart(local.Year, local.Month);
    }

    public static DateTimeOffset AddSaoPauloMonths(DateTimeOffset start, int months)
    {
        var local = SaoPauloLocal(start).AddMonths(months);
        return SaoPauloMonthStart(local.Year, local.Month);
    }

    public static DateTimeOffset AddSaoPauloMonthExact(DateTimeOffset t) =>
        new((t.UtcDateTime + SaoPauloOffset).AddMonths(1) - SaoPauloOffset, TimeSpan.Zero);

    public static string MonthText(DateTimeOffset start) =>
        SaoPauloLocal(start).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static bool TryParseMonth(string text, out DateTimeOffset start)
    {
        start = default;
        if (!DateTime.TryParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
            return false;
        start = SaoPauloMonthStart(month.Year, month.Month);
        return true;
    }

    public static DateOnly SaoPauloToday() => DateOnly.FromDateTime(SaoPauloLocal(DateTimeOffset.UtcNow));
}
