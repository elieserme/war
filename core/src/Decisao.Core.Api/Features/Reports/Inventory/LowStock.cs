using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineLowStock() =>
        new("low-stock", "Estoque baixo", "Abaixo do mínimo, com sugestão de compra.", "reports.stock", "portrait",
        [
            new("sku", "SKU", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("available", "Disponível", "quantity"),
            new("minStock", "Mínimo", "quantity"),
            new("maxStock", "Máximo", "quantity"),
            new("suggestion", "Comprar", "quantity", Total: true)
        ], SupportedFormats,
        [
            new("warehouseId", "Depósito", "uuid")
        ], "estoque-baixo") { RequiresCatalogScope = true };

    private static async Task<Dictionary<string, string?>[]> QueryLowStockAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var warehouseId = ParseGuid(query["warehouseId"].FirstOrDefault(), "warehouseId");

        var qb = new SqlQueryBuilder("""
            select p.sku, p.name, coalesce(u.code, 'UN'), p.min_stock, p.max_stock,
                   coalesce((select sum(b.quantity - b.reserved_quantity)
                             from stock_balance b
                             join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
                             where b.company_uuid = p.company_uuid and b.product_id = p.id
            """);
        if (warehouseId.HasValue) qb.Push(" and b.warehouse_id = ").Bind(warehouseId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        qb.Push("""
                   ), 0)
            from active_product p
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where p.tenant_id =
            """).BindTenant(caller, "p.")
              .Push(" and p.active and p.controls_stock and p.kind = 'product' and p.min_stock > 0 order by p.name limit 20000");

        var rows = new List<Dictionary<string, string?>>();
        var cmd = conn.Sql(qb.Sql);
        await using var r = await cmd.ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var min = r.GetDecimal(3);
            var max = r.IsDBNull(4) ? (decimal?)null : r.GetDecimal(4);
            var avail = r.GetDecimal(5);
            if (avail >= min) continue;
            var target = max ?? min;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["sku"] = r.GetString(0),
                ["name"] = r.GetString(1),
                ["unit"] = r.GetString(2),
                ["available"] = Qty(avail),
                ["minStock"] = Qty(min),
                ["maxStock"] = max.HasValue ? Qty(max.Value) : null,
                ["suggestion"] = Qty(Math.Max(target - avail, 0m))
            });
        }
        return [.. rows];
    }
}
