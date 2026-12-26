using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineStockPosition() =>
        new("stock-position", "Posição de estoque", "Físico, reservado e disponível por depósito.", "reports.stock", "landscape",
        [
            new("sku", "SKU", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("warehouse", "Depósito", "text"),
            new("quantity", "Físico", "quantity", Total: true),
            new("reserved", "Reservado", "quantity", Total: true),
            new("available", "Disponível", "quantity", Total: true),
            new("minStock", "Mínimo", "quantity"),
            new("location", "Localização", "text")
        ], SupportedFormats,
        [
            new("warehouseId", "Depósito", "uuid"),
            new("categoryId", "Categoria", "uuid"),
            new("nonZero", "Sem saldo zero", "boolean", false, "true"),
            new("belowMin", "Abaixo do mínimo", "boolean", false, "false")
        ], "posicao-de-estoque") { RequiresCatalogScope = true };

    private static async Task<Dictionary<string, string?>[]> QueryStockPositionAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var warehouseId = ParseGuid(query["warehouseId"].FirstOrDefault(), "warehouseId");
        var categoryId = ParseGuid(query["categoryId"].FirstOrDefault(), "categoryId");
        var nonZero = ParseBool(query["nonZero"].FirstOrDefault(), "nonZero", defaultValue: true);
        var belowMin = ParseBool(query["belowMin"].FirstOrDefault(), "belowMin", defaultValue: false);

        var qb = new SqlQueryBuilder("""
            select p.sku, p.name, coalesce(u.code, 'UN'), w.name, b.quantity, b.reserved_quantity, p.min_stock, p.location
            from stock_balance b
            join active_product p on p.company_uuid = b.company_uuid and p.id = b.product_id
            join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where b.tenant_id =
            """).BindTenant(caller, "b.");

        if (warehouseId.HasValue) qb.Push(" and b.warehouse_id = ").Bind(warehouseId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (categoryId.HasValue)
        {
            qb.Push(" and p.category_id in ");
            ProductsEndpoints.PushSubcategoriesSql(qb, caller, categoryId.Value);
        }
        if (nonZero) qb.Push(" and b.quantity <> 0");
        if (belowMin) qb.Push(" and p.min_stock > 0 and b.quantity - b.reserved_quantity < p.min_stock");
        qb.Push(" order by p.name, w.name limit 20000");

        var rows = new List<Dictionary<string, string?>>();
        var cmd = conn.Sql(qb.Sql);
        await using var r = await cmd.ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var qty = r.GetDecimal(4);
            var res = r.GetDecimal(5);
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["sku"] = r.GetString(0),
                ["name"] = r.GetString(1),
                ["unit"] = r.GetString(2),
                ["warehouse"] = r.GetString(3),
                ["quantity"] = Qty(qty),
                ["reserved"] = Qty(res),
                ["available"] = Qty(qty - res),
                ["minStock"] = Qty(r.GetDecimal(6)),
                ["location"] = r.IsDBNull(7) ? null : r.GetString(7)
            });
        }
        return [.. rows];
    }
}
