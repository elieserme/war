using System.Data.Common;
using System.Globalization;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Dashboard;

public sealed record SalesPeriodFigure(
    [property: JsonPropertyName("count")] long Count,
    [property: JsonPropertyName("total")] string Total,
    [property: JsonPropertyName("averageTicket")] string AverageTicket);

public sealed record DashboardSalesSection(
    [property: JsonPropertyName("current")] SalesPeriodFigure Current,
    [property: JsonPropertyName("previous")] SalesPeriodFigure Previous,
    [property: JsonPropertyName("totalChangePercent")] string? TotalChangePercent);

public sealed record DashboardStatusCount(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("count")] long Count);

public sealed record DashboardDueTotals(
    [property: JsonPropertyName("today")] string Today,
    [property: JsonPropertyName("overdue")] string Overdue);

public sealed record DashboardAccountBalance(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("balance")] string Balance);

public sealed record TopProductItem(
    [property: JsonPropertyName("productId")] Guid ProductId,
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("quantity")] string Quantity,
    [property: JsonPropertyName("total")] string Total);

public sealed record DashboardSummaryResponse(
    [property: JsonPropertyName("dateFrom")] string DateFrom,
    [property: JsonPropertyName("dateTo")] string DateTo,
    [property: JsonPropertyName("sales")] DashboardSalesSection Sales,
    [property: JsonPropertyName("serviceOrders")] DashboardStatusCount[]? ServiceOrders,
    [property: JsonPropertyName("receivable")] DashboardDueTotals? Receivable,
    [property: JsonPropertyName("payable")] DashboardDueTotals? Payable,
    [property: JsonPropertyName("accounts")] DashboardAccountBalance[]? Accounts,
    [property: JsonPropertyName("lowStock")] long LowStock,
    [property: JsonPropertyName("salesToReview")] long SalesToReview,
    [property: JsonPropertyName("topProducts")] TopProductItem[] TopProducts);

public sealed record SalesChartPoint(
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("count")] long Count,
    [property: JsonPropertyName("total")] string Total);

/// <summary>
/// Port of api/internal/dashboard/dashboard.go: batched KPIs and time-series sales chart.
/// </summary>
public static partial class DashboardEndpoints
{
    private static readonly string[] OpenServiceOrderStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"];

    public static void MapDashboardEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/dashboard").WithTags("Dashboard");
        group.MapGet("/summary", GetSummaryAsync).WithSummary("Get dashboard KPIs for the selected period");
        group.MapGet("/sales-chart", GetSalesChartAsync).WithSummary("Get daily/weekly/monthly sales time series");
    }

    public static (DateOnly From, DateOnly To) ResolvePeriod(IQueryCollection query, string fallback)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3)); // America/Sao_Paulo
        var name = query["period"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(name)) name = fallback;

        switch (name)
        {
            case "today": return (today, today);
            case "7d": return (today.AddDays(-6), today);
            case "30d": return (today.AddDays(-29), today);
            case "month": return (new DateOnly(today.Year, today.Month, 1), today);
            case "custom":
                var from = ParseDate(query["dateFrom"].FirstOrDefault(), "dateFrom");
                var to = ParseDate(query["dateTo"].FirstOrDefault(), "dateTo");
                if (to < from || (to.DayNumber - from.DayNumber) >= 366)
                    throw ProblemException.Invalid("dateTo", "Período inválido (até 366 dias).");
                return (from, to);
            default:
                throw ProblemException.Invalid("period", "Use today, 7d, 30d, month ou custom.");
        }
    }

    private static async Task<IResult> GetSalesChartAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "dashboard.read", ct);
        var (from, to) = ResolvePeriod(ctx.Request.Query, "30d");
        var groupBy = ctx.Request.Query["groupBy"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(groupBy)) groupBy = "day";
        if (groupBy is not ("day" or "week" or "month"))
            throw ProblemException.Invalid("groupBy", "Use day, week ou month.");

        var storeId = ParseOptionalGuid(ctx.Request.Query["storeId"].FirstOrDefault(), "storeId");
        caller.RequireStoreAccess(storeId);

        var sales = new Dictionary<DateOnly, (long Count, decimal Total)>();

        if (caller.Can("sales.read"))
        {
            await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var qb = BuildSalesWhere("select (o.completed_at at time zone interval '-03:00')::date, count(*), sum(o.total) from active_sales_order o", caller, from, to, storeId);
                qb.Push(" group by 1");
                var cmd = conn.Sql(qb.Sql);
                await using var r = await cmd.ExecuteReaderAsync([.. qb.Parameters], cancellationToken: token);
                while (await r.ReadAsync(token))
                {
                    var b = BucketOf(r.GetFieldValue<DateOnly>(0), groupBy);
                    var current = sales.GetValueOrDefault(b);
                    sales[b] = (current.Count + r.GetInt64(1), current.Total + r.GetDecimal(2));
                }
                return true;
            }, ct);
        }

        var points = new List<SalesChartPoint>();
        for (var d = BucketOf(from, groupBy); d <= to; d = NextBucket(d, groupBy))
        {
            var (count, total) = sales.GetValueOrDefault(d);
            points.Add(new SalesChartPoint(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                count, total == 0m ? "0.00" : Money(total)));
        }
        return Results.Ok(points.ToArray());
    }

    private static async Task<(SalesPeriodFigure Figure, decimal Total)> ReadSalesFigureAsync(DbDataReader r, CancellationToken ct)
    {
        long count = 0;
        decimal total = 0m;
        if (await r.ReadAsync(ct))
        {
            count = r.GetInt64(0);
            total = r.GetDecimal(1);
        }
        var avg = count > 0 ? FinanceLedgerService.Scale2(total / count) : 0m;
        return (new SalesPeriodFigure(count, Money(total), Money(avg)), total);
    }

    private static SqlQueryBuilder BuildSalesWhere(string selectFrom, CallerContext caller, DateOnly from, DateOnly to, Guid? storeId)
    {
        var startUtc = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endUtc = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var qb = new SqlQueryBuilder(selectFrom + " where o.tenant_id = ").BindTenant(caller, "o.")
            .Push(" and o.status = 'completed' and o.completed_at >= ").Bind(startUtc)
            .Push(" and o.completed_at < ").Bind(endUtc);

        if (storeId.HasValue) qb.Push(" and o.store_id = ").Bind(storeId.Value);
        else if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (!caller.Can("sales.view_all")) qb.Push(" and o.seller_id = ").Bind(caller.UserId);
        return qb;
    }

    private static DateOnly BucketOf(DateOnly d, string groupBy) => groupBy switch
    {
        "week" => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)), // Monday
        "month" => new DateOnly(d.Year, d.Month, 1),
        _ => d
    };

    private static DateOnly NextBucket(DateOnly d, string groupBy) => groupBy switch
    {
        "week" => d.AddDays(7),
        "month" => d.AddMonths(1),
        _ => d.AddDays(1)
    };

    private static DateOnly ParseDate(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw) || !DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.Invalid(field, "Informe a data (AAAA-MM-DD).");
        return d;
    }

    private static Guid? ParseOptionalGuid(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Guid.TryParse(raw.Trim(), out var id)) throw ProblemException.BadRequest($"Valor inválido no filtro '{field}'.");
        return id;
    }

    private static string Money(decimal v) => FinanceLedgerService.Scale2(v).ToString("0.00", CultureInfo.InvariantCulture);
}
