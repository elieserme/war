using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private sealed record ValidatedSale(CompanyParityEndpoints.ParsedSettings Settings,
        IReadOnlyDictionary<Guid, ProductStockInfo> Products, List<ChildRow> PendingItems);

    private sealed record SaleProduct(string Name, string Unit, decimal Price);

    private static async Task<Dictionary<Guid, SaleProduct>> LoadSaleProductsAsync(
        DbWriteTx tx, List<ChildRow> items, CancellationToken ct)
    {
        var spec = OrderSpec.Children[0];
        var ids = items.Select(row => (Guid)row.Get(spec, "productId")!).Distinct().ToArray();
        await using var cmd = tx.CreateCommand("""
            select p.id, p.name, p.sale_price, p.promo_price, p.promo_starts_at, p.promo_ends_at, u.code
            from active_product p
            join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where p.tenant_id = public.core_tenant($1) and p.company_uuid = public.core_company($1) and p.id = any($2)
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(ids);
        var products = new Dictionary<Guid, SaleProduct>(ids.Length);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var promotion = !r.IsDBNull(3)
                && (r.IsDBNull(4) || r.GetFieldValue<DateTimeOffset>(4) <= tx.Now)
                && (r.IsDBNull(5) || r.GetFieldValue<DateTimeOffset>(5) > tx.Now);
            products.Add(r.GetGuid(0), new(r.GetString(1), r.GetString(6), r.GetDecimal(promotion ? 3 : 2)));
        }
        return products;
    }

    private static async Task<Dictionary<Guid, PaymentMethodMeta>> LoadSalePaymentsAsync(
        DbWriteTx tx, List<ChildRow> payments, CancellationToken ct)
    {
        if (payments.Count == 0) return [];
        var spec = OrderSpec.Children[1];
        var ids = payments.Select(row => (Guid)row.Get(spec, "paymentMethodId")!).Distinct().ToArray();
        await using var cmd = tx.CreateCommand("""
            select id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                   generates_receivable, allows_change, active
            from active_payment_method
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2)
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(ids);
        var methods = new Dictionary<Guid, PaymentMethodMeta>(ids.Length);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var id = r.GetGuid(0);
            methods.Add(id, new(id, r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3),
                r.GetDecimal(4), r.GetInt32(5), r.GetInt16(6), r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9)));
        }
        return methods;
    }
}
