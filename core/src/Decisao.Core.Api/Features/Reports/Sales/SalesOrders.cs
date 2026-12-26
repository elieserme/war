using System.Buffers;
using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineSalesOrders() =>
        new("sales-orders", "Vendas detalhadas", "Cada venda com cliente, vendedor e pagamentos.", "reports.sales", "landscape",
        [
            new("code", "Número", "text"),
            new("issueDate", "Data", "date"),
            new("customer", "Cliente", "text"),
            new("seller", "Vendedor", "text"),
            new("status", "Situação", "text"),
            new("methods", "Pagamento", "text"),
            new("discount", "Desconto", "money", Total: true),
            new("total", "Total", "money", Total: true)
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("status", "Situação", "enum"),
            new("sellerId", "Vendedor", "uuid"),
            new("customerId", "Cliente", "uuid"),
            new("storeId", "Loja", "uuid")
        ], "vendas-detalhadas");

    private static async Task<Dictionary<string, string?>[]> QuerySalesOrdersAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var status = query["status"].FirstOrDefault()?.Trim();
        var sellerId = caller.Can(SalesViewAllPermission)
            ? ParseGuid(query["sellerId"].FirstOrDefault(), "sellerId")
            : caller.UserId;
        var customerId = ParseGuid(query["customerId"].FirstOrDefault(), "customerId");
        var storeId = ParseGuid(query["storeId"].FirstOrDefault(), "storeId");
        if (storeId.HasValue) caller.RequireStoreAccess(storeId.Value);

        var qb = new SqlQueryBuilder("""
            select o.id, o.code, o.issue_date, coalesce(nullif(o.customer_name, ''), 'Consumidor final'),
                   u.name, o.status, o.discount_amount, o.total
            from active_sales_order o
            left join custom_user u on u.id = o.seller_id
            where o.tenant_id =
            """).BindTenant(caller, "o.")
              .Push(" and o.issue_date >= ").Bind(from)
              .Push(" and o.issue_date <= ").Bind(to);

        if (!string.IsNullOrEmpty(status)) qb.Push(" and o.status = ").Bind(status);
        if (sellerId.HasValue) qb.Push(" and o.seller_id = ").Bind(sellerId.Value);
        if (customerId.HasValue) qb.Push(" and o.customer_id = ").Bind(customerId.Value);
        if (storeId.HasValue) qb.Push(" and o.store_id = ").Bind(storeId.Value);
        else if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        qb.Push(" order by o.issue_date, o.number limit 20000");

        var orders = new List<(Guid Id, string Code, DateOnly Date, string Customer, string? Seller, string Status, decimal Disc, decimal Total)>();
        await using (var r = await conn.Sql(qb.Sql).ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
            {
                orders.Add((
                    r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2),
                    r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetString(5), r.GetDecimal(6), r.GetDecimal(7)));
            }
        }

        var methodsByOrder = new Dictionary<Guid, List<string>>();
        if (orders.Count > 0)
        {
            var ids = orders.Select(o => o.Id).ToArray();
            var pCmd = conn.Sql("""
                select p.sales_order_id, m.name
                from active_sales_order_payment p
                join active_payment_method m on m.company_uuid = p.company_uuid and m.id = p.payment_method_id
                where p.tenant_id = $1 and p.company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and p.sales_order_id = any($3)
                order by m.sort_order, m.name
                """);
            await using var pr = await pCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, ids], cancellationToken: ct);
            while (await pr.ReadAsync(ct))
            {
                var oid = pr.GetGuid(0);
                var mName = pr.GetString(1);
                if (!methodsByOrder.TryGetValue(oid, out var list))
                    methodsByOrder[oid] = list = [];
                if (!list.Contains(mName)) list.Add(mName);
            }
        }

        var rows = new List<Dictionary<string, string?>>(orders.Count);
        foreach (var o in orders)
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["code"] = o.Code,
                ["issueDate"] = o.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["customer"] = o.Customer,
                ["seller"] = o.Seller,
                ["status"] = TranslateSalesStatus(o.Status),
                ["methods"] = methodsByOrder.TryGetValue(o.Id, out var list) ? string.Join(", ", list) : string.Empty,
                ["discount"] = Money(o.Disc),
                ["total"] = Money(o.Total)
            });
        }
        return [.. rows];
    }
}
