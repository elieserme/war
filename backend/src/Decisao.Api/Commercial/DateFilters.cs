namespace Decisao.Api.Commercial;

internal abstract partial class CommercialService
{
    /// <summary>Parses an optional finance date filter.</summary>
    protected DateOnly? FinanceDate(string key) => Query(key) is not string raw ? null :
        DateOnly.TryParseExact(raw, "yyyy-MM-dd", out var value) ? value : throw Problem(400, "bad_request");

    /// <summary>Validates the date range used by statements and reports.</summary>
    protected (DateOnly From, DateOnly To) Period()
    {
        var today = Today;
        var start = FinanceDate("dateFrom") ?? new DateOnly(today.Year, today.Month, 1);
        var end = FinanceDate("dateTo") ?? start.AddDays(DateTime.DaysInMonth(start.Year, start.Month) - start.Day);
        if (start > end) throw Invalid("dateFrom");
        return (start, end);
    }
}
