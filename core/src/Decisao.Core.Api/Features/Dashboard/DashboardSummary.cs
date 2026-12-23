using System.Globalization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Dashboard;

public static partial class DashboardEndpoints
{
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
                    select sales.product_id, p.sku, p.name, sales.quantity, sales.total
                    from (
                        select i.tenant_id, i.company_uuid, i.product_id, sum(i.quantity) as quantity, sum(i.total) as total
                        from active_sales_order_item i
                        join active_sales_order o on o.tenant_id = i.tenant_id and o.company_uuid = i.company_uuid
                            and o.id = i.sales_order_id
                    """, caller, from, to, storeId);
                topQb.Push("""
                     group by i.tenant_id, i.company_uuid, i.product_id
                    ) sales
                    join active_product p on p.tenant_id = sales.tenant_id and p.company_uuid = sales.company_uuid
                        and p.id = sales.product_id
                    order by sales.total desc, sales.product_id limit 10
                    """);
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
                    join active_financial_title t on t.tenant_id = i.tenant_id and t.company_uuid = i.company_uuid and t.id = i.title_id
                    where i.tenant_id = $1 and i.company_uuid = $3 and i.due_date <= $2 and i.status in ('open', 'partial')
                    """);
                fCmd.Parameters.AddWithValue(caller.TenantId);
                fCmd.Parameters.AddWithValue(today);
                fCmd.Parameters.AddWithValue(caller.CompanyUuid);
                batch.BatchCommands.Add(fCmd);
            }

            if (canAccounts)
            {
                var bCmd = new NpgsqlBatchCommand("""
                    select id, name, kind, current_balance
                    from active_financial_account
                    where tenant_id = $1 and company_uuid = $2 and active and deleted_at is null
                    order by name, id
                    """);
                bCmd.Parameters.AddWithValue(caller.TenantId);
                bCmd.Parameters.AddWithValue(caller.CompanyUuid);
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
}
