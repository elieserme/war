using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private sealed record ValidatedSale(CompanyParityEndpoints.ParsedSettings Settings,
        IReadOnlyDictionary<Guid, ProductStockInfo> Products, List<ChildRow> PendingItems);

    private sealed record SaleProduct(string Name, string Unit, decimal Price);

    private static async Task<(Dictionary<Guid, SaleProduct> Prices, Dictionary<Guid, ProductStockInfo> Stock)>
        LoadSaleProductsAsync(DbWriteTx tx, CallerContext caller, List<ChildRow> items, CancellationToken ct)
    {
        var spec = OrderSpec.Children[0];
        var ids = items.Select(row => (Guid)row.Get(spec, "productId")!).Distinct().ToArray();
        var cmd = tx.Sql("""
            select p.id, p.name, p.sale_price, p.promo_price, p.promo_starts_at, p.promo_ends_at, u.code,
                   p.sku, p.kind, p.controls_stock, p.cost_price, p.tracking
            from active_product p
            join active_unit u on u.tenant_id = p.tenant_id and u.company_uuid = p.company_uuid and u.id = p.unit_id
            where p.tenant_id = $1 and p.company_uuid = $2 and p.id = any($3)
            """);
        var products = new Dictionary<Guid, SaleProduct>(ids.Length);
        var stock = new Dictionary<Guid, ProductStockInfo>(ids.Length);
        await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var promotion = !r.IsDBNull(3)
                && (r.IsDBNull(4) || r.GetFieldValue<DateTimeOffset>(4) <= tx.Now)
                && (r.IsDBNull(5) || r.GetFieldValue<DateTimeOffset>(5) > tx.Now);
            var id = r.GetGuid(0);
            stock.Add(id, new(id, r.GetString(7), r.GetString(8), r.GetBoolean(9), r.GetDecimal(10), r.GetString(11)));
            products.Add(id, new(r.GetString(1), r.GetString(6), r.GetDecimal(promotion ? 3 : 2)));
        }
        return (products, stock);
    }

    private static async Task<(Dictionary<Guid, PaymentMethodMeta> Methods, Guid? Revenue, Guid? Fee)>
        LoadSalePaymentsAsync(DbWriteTx tx, CallerContext caller, List<ChildRow> payments, CancellationToken ct)
    {
        var spec = OrderSpec.Children[1];
        var ids = payments.Select(row => (Guid)row.Get(spec, "paymentMethodId")!).Distinct().ToArray();
        var batch = new PgReadBatch(tx.Connection, tx.Transaction);
        if (ids.Length > 0)
            batch.Add("""
                select id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                       generates_receivable, allows_change, active
                from active_payment_method
                where tenant_id = $1 and company_uuid = $2 and id = any($3)
                """, [caller.TenantId, caller.CompanyUuid, ids]);

        batch.Add("""
            select distinct on (code) code, id
            from active_financial_category
            where tenant_id = $1 and company_uuid = $2 and code in ('1.01', '2.11')
            order by code, id
            """, [caller.TenantId, caller.CompanyUuid]);
        var methods = new Dictionary<Guid, PaymentMethodMeta>(ids.Length);
        await using var r = await batch.ExecuteReaderAsync(ct);
        if (ids.Length > 0)
        {
            while (await r.ReadAsync(ct))
            {
                var id = r.GetGuid(0);
                methods.Add(id, new(id, r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3),
                    r.GetDecimal(4), r.GetInt32(5), r.GetInt16(6), r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9)));
            }
            await r.NextResultAsync(ct);
        }

        Guid? revenue = null, fee = null;
        while (await r.ReadAsync(ct))
        {
            if (r.GetString(0) == "1.01") revenue = r.GetGuid(1);
            else fee = r.GetGuid(1);
        }
        return (methods, revenue, fee);
    }
}
