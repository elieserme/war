namespace Decisao.Core.Api.Infrastructure.Data;

/// <summary>The dates of the companies are those of São Paulo (Go's core.Today and core.LocalDate).</summary>
public static class LocalDates
{
    private static readonly TimeZoneInfo SaoPaulo = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public static DateOnly Today() => Of(DateTimeOffset.UtcNow);

    public static DateOnly Of(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, SaoPaulo).DateTime);
}
