using System.Globalization;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Dashboard;

public sealed record SalesPeriodFigure(
    [property: JsonPropertyName("count")] long Count,
    [property: JsonPropertyName("total")] string Total,
    [property: JsonPropertyName("averageTicket")] string AverageTicket);

public sealed record DashboardSalesSection(
    [property: JsonPropertyName("current")] SalesPeriodFigure Current,
    [property: JsonPropertyName("previous")] SalesPeriodFigure Previous);

public sealed record DashboardFinanceSummary(
    [property: JsonPropertyName("receivableDueToday")] string ReceivableDueToday,
    [property: JsonPropertyName("receivableOverdue")] string ReceivableOverdue,
    [property: JsonPropertyName("payableDueToday")] string PayableDueToday,
    [property: JsonPropertyName("payableOverdue")] string PayableOverdue,
    [property: JsonPropertyName("totalBalance")] string TotalBalance);

public sealed record TopProductItem(
    [property: JsonPropertyName("productId")] Guid ProductId,
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("quantity")] string Quantity,
    [property: JsonPropertyName("total")] string Total);

public sealed record DashboardSummaryResponse(
    [property: JsonPropertyName("dateFrom")] string DateFrom,
    [property: JsonPropertyName("dateTo")] string DateTo,
    [property: JsonPropertyName("sales")] DashboardSalesSection? Sales,
    [property: JsonPropertyName("serviceOrders")] Dictionary<string, long>? ServiceOrders,
    [property: JsonPropertyName("finance")] DashboardFinanceSummary? Finance,
    [property: JsonPropertyName("lowStockCount")] long? LowStockCount,
    [property: JsonPropertyName("topProducts")] TopProductItem[] TopProducts);

public sealed record SalesChartPoint(
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("count")] long Count,
    [property: JsonPropertyName("total")] string Total);

/// <summary>
/// Port of api/internal/dashboard/dashboard.go: batched KPIs and time-series sales chart.
/// </summary>
public static class DashboardEndpoints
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

    private static async Task<IResult> GetSummaryAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "dashboard.read", ct);
        var (from, to) = ResolvePeriod(ctx.Request.Query, "30d");
        var spanDays = (to.DayNumber - from.DayNumber) + 1;
        var prevFrom = from.AddDays(-spanDays);
        var prevTo = from.AddDays(-1);
        var storeId = ParseOptionalGuid(ctx.Request.Query["storeId"].FirstOrDefault(), "storeId");
        caller.RequireStoreAccess(storeId);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));

        var result = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var canSales = caller.Can("sales.read");
            var canOs = caller.Can("service_orders.read");
            var canTitles = caller.Can("financial_titles.read");
            var canAccounts = caller.Can("financial_accounts.read");
            var canStock = caller.Can("stock.read");

            await using var batch = new NpgsqlBatch(conn);

            if (canSales)
            {
                batch.BatchCommands.Add(BuildSalesWhere(
                    "select count(*), coalesce(sum(o.total), 0) from sales_order o", caller, from, to, storeId).BuildBatchCommand());
                batch.BatchCommands.Add(BuildSalesWhere(
                    "select count(*), coalesce(sum(o.total), 0) from sales_order o", caller, prevFrom, prevTo, storeId).BuildBatchCommand());

                var topQb = BuildSalesWhere("""
                    select i.product_id, p.sku, p.name, sum(i.quantity), sum(i.total)
                    from sales_order_item i
                    join sales_order o on o.tenant_id = i.tenant_id and o.id = i.sales_order_id
                    join product p on p.tenant_id = i.tenant_id and p.id = i.product_id
                    """, caller, from, to, storeId);
                topQb.Push(" group by i.product_id, p.sku, p.name order by sum(i.total) desc limit 10");
                batch.BatchCommands.Add(topQb.BuildBatchCommand());
            }

            if (canOs)
            {
                var qb = new SqlQueryBuilder("select status, count(*) from service_order where tenant_id = ")
                    .Bind(caller.CompanyId).Push(" and status = any(").Bind(OpenServiceOrderStatuses).Push(")");
                if (storeId.HasValue) qb.Push(" and store_id = ").Bind(storeId.Value);
                else if (caller.HasStoreRestriction) qb.Push(" and store_id = any(").Bind(caller.Access.StoreIds).Push(")");
                if (!caller.Can("service_orders.view_all"))
                    qb.Push(" and (technician_id = ").Bind(caller.UserId).Push(" or attendant_id = ").Bind(caller.UserId).Push(")");
                qb.Push(" group by status");
                batch.BatchCommands.Add(qb.BuildBatchCommand());
            }

            if (canTitles)
            {
                var fCmd = new NpgsqlBatchCommand("""
                    select coalesce(sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable' and i.due_date = $2), 0),
                           coalesce(sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable' and i.due_date < $2), 0),
                           coalesce(sum(i.amount - i.paid_amount) filter (where t.kind = 'payable' and i.due_date = $2), 0),
                           coalesce(sum(i.amount - i.paid_amount) filter (where t.kind = 'payable' and i.due_date < $2), 0)
                    from financial_installment i
                    join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id
                    where i.tenant_id = $1 and i.status in ('open', 'partial')
                    """);
                fCmd.Parameters.AddWithValue(caller.CompanyId);
                fCmd.Parameters.AddWithValue(today);
                batch.BatchCommands.Add(fCmd);
            }

            if (canAccounts)
            {
                var bCmd = new NpgsqlBatchCommand("select coalesce(sum(current_balance), 0) from financial_account where tenant_id = $1 and active");
                bCmd.Parameters.AddWithValue(caller.CompanyId);
                batch.BatchCommands.Add(bCmd);
            }

            if (canStock)
            {
                var qb = new SqlQueryBuilder("""
                    select count(*) from product p
                    where p.tenant_id = 
                    """).Bind(caller.CompanyId)
                    .Push(" and p.active and p.controls_stock and p.min_stock > 0 and coalesce((select sum(b.quantity) from stock_balance b where b.tenant_id = p.tenant_id and b.product_id = p.id");
                if (storeId.HasValue)
                    qb.Push(" and b.warehouse_id in (select w.id from warehouse w where w.tenant_id = p.tenant_id and w.store_id = ").Bind(storeId.Value).Push(")");
                qb.Push("), 0) < p.min_stock");
                batch.BatchCommands.Add(qb.BuildBatchCommand());
            }

            DashboardSalesSection? salesSection = null;
            var topProducts = Array.Empty<TopProductItem>();
            Dictionary<string, long>? osCounts = null;
            DashboardFinanceSummary? finSection = null;
            long? lowStock = null;

            if (batch.BatchCommands.Count > 0)
            {
                await using var r = await batch.ExecuteReaderAsync(token);
                var first = true;

                async Task AdvanceAsync()
                {
                    if (first) first = false;
                    else await r.NextResultAsync(token);
                }

                if (canSales)
                {
                    await AdvanceAsync();
                    var curr = await ReadSalesFigureAsync(r, token);

                    await AdvanceAsync();
                    var prev = await ReadSalesFigureAsync(r, token);
                    salesSection = new DashboardSalesSection(curr, prev);

                    await AdvanceAsync();
                    var list = new List<TopProductItem>(10);
                    while (await r.ReadAsync(token))
                    {
                        list.Add(new TopProductItem(
                            r.GetGuid(0), r.GetString(1), r.GetString(2),
                            Math.Round(r.GetDecimal(3), 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                            Money(r.GetDecimal(4))));
                    }
                    topProducts = list.Count == 0 ? [] : [.. list];
                }

                if (canOs)
                {
                    await AdvanceAsync();
                    osCounts = new Dictionary<string, long>(StringComparer.Ordinal);
                    while (await r.ReadAsync(token)) osCounts[r.GetString(0)] = r.GetInt64(1);
                }

                if (canTitles || canAccounts)
                {
                    decimal recToday = 0m, recOverdue = 0m, payToday = 0m, payOverdue = 0m, totalBal = 0m;
                    if (canTitles)
                    {
                        await AdvanceAsync();
                        if (await r.ReadAsync(token))
                        {
                            recToday = r.GetDecimal(0);
                            recOverdue = r.GetDecimal(1);
                            payToday = r.GetDecimal(2);
                            payOverdue = r.GetDecimal(3);
                        }
                    }

                    if (canAccounts)
                    {
                        await AdvanceAsync();
                        if (await r.ReadAsync(token))
                            totalBal = r.GetDecimal(0);
                    }

                    finSection = new DashboardFinanceSummary(Money(recToday), Money(recOverdue), Money(payToday), Money(payOverdue), Money(totalBal));
                }

                if (canStock)
                {
                    await AdvanceAsync();
                    lowStock = await r.ReadAsync(token) ? r.GetInt64(0) : 0L;
                }
            }

            return new DashboardSummaryResponse(
                from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                salesSection, osCounts, finSection, lowStock, topProducts);
        }, ct);

        return Results.Ok(result);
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

        var buckets = new List<DateOnly>();
        var counts = new Dictionary<DateOnly, long>();
        var totals = new Dictionary<DateOnly, decimal>();

        for (var d = BucketOf(from, groupBy); d <= to; d = NextBucket(d, groupBy))
        {
            buckets.Add(d);
            counts[d] = 0;
            totals[d] = 0m;
        }

        if (caller.Can("sales.read"))
        {
            await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var qb = BuildSalesWhere("select ((o.completed_at at time zone 'UTC') - interval '3 hours')::date, count(*), sum(o.total) from sales_order o", caller, from, to, storeId);
                qb.Push(" group by 1");
                await using var cmd = qb.BuildCommand(conn);
                await using var r = await cmd.ExecuteReaderAsync(token);
                while (await r.ReadAsync(token))
                {
                    var b = BucketOf(r.GetFieldValue<DateOnly>(0), groupBy);
                    if (totals.ContainsKey(b))
                    {
                        counts[b] += r.GetInt64(1);
                        totals[b] += r.GetDecimal(2);
                    }
                }
                return true;
            }, ct);
        }

        var points = buckets.Select(d => new SalesChartPoint(
            d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            counts[d],
            Money(totals[d]))).ToArray();

        return Results.Ok(points);
    }

    private static async Task<SalesPeriodFigure> ReadSalesFigureAsync(NpgsqlDataReader r, CancellationToken ct)
    {
        long count = 0;
        decimal total = 0m;
        if (await r.ReadAsync(ct))
        {
            count = r.GetInt64(0);
            total = r.GetDecimal(1);
        }
        var avg = count > 0 ? FinanceLedgerService.Scale2(total / count) : 0m;
        return new SalesPeriodFigure(count, Money(total), Money(avg));
    }

    private static SqlQueryBuilder BuildSalesWhere(string selectFrom, CallerContext caller, DateOnly from, DateOnly to, Guid? storeId)
    {
        var startUtc = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endUtc = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var qb = new SqlQueryBuilder(selectFrom + " where o.tenant_id = ").Bind(caller.CompanyId)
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
