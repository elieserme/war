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
                    "select count(*), coalesce(sum(o.total), 0) from active_sales_order o", caller, from, to, storeId).BuildBatchCommand());
                batch.BatchCommands.Add(BuildSalesWhere(
                    "select count(*), coalesce(sum(o.total), 0) from active_sales_order o", caller, prevFrom, prevTo, storeId).BuildBatchCommand());

                var topQb = BuildSalesWhere("""
                    select i.product_id, p.sku, p.name, sum(i.quantity), sum(i.total)
                    from active_sales_order_item i
                    join active_sales_order o on o.company_uuid = i.company_uuid and o.id = i.sales_order_id
                    join active_product p on p.company_uuid = i.company_uuid and p.id = i.product_id
                    """, caller, from, to, storeId);
                topQb.Push(" group by i.product_id, p.sku, p.name order by sum(i.total) desc limit 10");
                batch.BatchCommands.Add(topQb.BuildBatchCommand());

                var revQb = new SqlQueryBuilder("select count(*) from active_sales_order o where o.tenant_id = ")
                    .BindTenant(caller, "o.").Push(" and o.stock_review = true and o.status <> 'cancelled'");
                if (storeId.HasValue) revQb.Push(" and o.store_id = ").Bind(storeId.Value);
                else if (caller.HasStoreRestriction) revQb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
                if (!caller.Can("sales.view_all")) revQb.Push(" and o.seller_id = ").Bind(caller.UserId);
                batch.BatchCommands.Add(revQb.BuildBatchCommand());
            }

            if (canOs)
            {
                var qb = new SqlQueryBuilder("select status, count(*) from active_service_order where tenant_id = ")
                    .BindTenant(caller).Push(" and status = any(").Bind(OpenServiceOrderStatuses).Push(")");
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
                    select coalesce(sum(i.amount - i.paid_amount - i.credited_amount) filter (where t.kind = 'receivable' and i.due_date = $2), 0),
                           coalesce(sum(i.amount - i.paid_amount - i.credited_amount) filter (where t.kind = 'receivable' and i.due_date < $2), 0),
                           coalesce(sum(i.amount - i.paid_amount - i.credited_amount) filter (where t.kind = 'payable' and i.due_date = $2), 0),
                           coalesce(sum(i.amount - i.paid_amount - i.credited_amount) filter (where t.kind = 'payable' and i.due_date < $2), 0)
                    from active_financial_installment i
                    join active_financial_title t on t.company_uuid = i.company_uuid and t.id = i.title_id
                    where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1) and i.status in ('open', 'partial')
                    """);
                fCmd.Parameters.AddWithValue(caller.CompanyId);
                fCmd.Parameters.AddWithValue(today);
                batch.BatchCommands.Add(fCmd);
            }

            if (canAccounts)
            {
                var bCmd = new NpgsqlBatchCommand("""
                    select id, name, kind, current_balance
                    from active_financial_account
                    where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and active
                    order by name, id
                    """);
                bCmd.Parameters.AddWithValue(caller.CompanyId);
                batch.BatchCommands.Add(bCmd);
            }

            if (canStock)
            {
                var qb = new SqlQueryBuilder("""
                    select count(*) from active_product p
                    where p.tenant_id = 
                    """).BindTenant(caller, "p.")
                    .Push(" and p.active and p.controls_stock and p.min_stock > 0 and coalesce((select sum(b.quantity) from stock_balance b where b.company_uuid = p.company_uuid and b.product_id = p.id");
                if (storeId.HasValue)
                    qb.Push(" and b.warehouse_id in (select w.id from active_warehouse w where w.company_uuid = p.company_uuid and w.store_id = ").Bind(storeId.Value).Push(")");
                qb.Push("), 0) < p.min_stock");
                batch.BatchCommands.Add(qb.BuildBatchCommand());
            }

            var zeroFig = new SalesPeriodFigure(0, "0.00", "0.00");
            var salesSection = new DashboardSalesSection(zeroFig, zeroFig, null);
            var topProducts = Array.Empty<TopProductItem>();
            long salesToReview = 0;
            DashboardStatusCount[]? osCounts = null;
            DashboardDueTotals? receivable = null;
            DashboardDueTotals? payable = null;
            DashboardAccountBalance[]? accounts = null;
            long lowStock = 0;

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
                    var (curr, currTotal) = await ReadSalesFigureAsync(r, token);

                    await AdvanceAsync();
                    var (prev, prevTotal) = await ReadSalesFigureAsync(r, token);
                    string? changePct = prevTotal > 0m
                        ? FinanceLedgerService.Scale2(((currTotal - prevTotal) / prevTotal) * 100m).ToString("0.00", CultureInfo.InvariantCulture)
                        : null;
                    salesSection = new DashboardSalesSection(curr, prev, changePct);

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

                    await AdvanceAsync();
                    salesToReview = await r.ReadAsync(token) ? r.GetInt64(0) : 0L;
                }

                if (canOs)
                {
                    await AdvanceAsync();
                    var byStatus = new Dictionary<string, long>(StringComparer.Ordinal);
                    while (await r.ReadAsync(token)) byStatus[r.GetString(0)] = r.GetInt64(1);
                    osCounts = OpenServiceOrderStatuses.Select(st => new DashboardStatusCount(st, byStatus.GetValueOrDefault(st))).ToArray();
                }

                if (canTitles)
                {
                    await AdvanceAsync();
                    decimal recToday = 0m, recOverdue = 0m, payToday = 0m, payOverdue = 0m;
                    if (await r.ReadAsync(token))
                    {
                        recToday = r.GetDecimal(0);
                        recOverdue = r.GetDecimal(1);
                        payToday = r.GetDecimal(2);
                        payOverdue = r.GetDecimal(3);
                    }
                    receivable = new DashboardDueTotals(Money(recToday), Money(recOverdue));
                    payable = new DashboardDueTotals(Money(payToday), Money(payOverdue));
                }

                if (canAccounts)
                {
                    await AdvanceAsync();
                    var accList = new List<DashboardAccountBalance>();
                    while (await r.ReadAsync(token))
                        accList.Add(new DashboardAccountBalance(r.GetGuid(0), r.GetString(1), r.GetString(2), Money(r.GetDecimal(3))));
                    accounts = [.. accList];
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
                salesSection, osCounts, receivable, payable, accounts, lowStock, salesToReview, topProducts);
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
                var qb = BuildSalesWhere("select ((o.completed_at at time zone 'UTC') - interval '3 hours')::date, count(*), sum(o.total) from active_sales_order o", caller, from, to, storeId);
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

    private static async Task<(SalesPeriodFigure Figure, decimal Total)> ReadSalesFigureAsync(NpgsqlDataReader r, CancellationToken ct)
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
