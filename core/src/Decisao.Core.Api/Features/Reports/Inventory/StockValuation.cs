using System.Globalization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineStockValuation() =>
        new("stock-valuation", "Valorização do estoque", "Estoque ao custo médio, por categoria.", "reports.stock", "portrait",
        [
            new("group", "Categoria", "text"),
            new("sku", "SKU", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("quantity", "Quantidade", "quantity", Total: true),
            new("averageCost", "Custo médio", "money"),
            new("total", "Total", "money", Total: true)
        ], SupportedFormats,
        [
            new("warehouseId", "Depósito", "uuid"),
            new("categoryId", "Categoria", "uuid")
        ], "valorizacao-do-estoque") { RequiresCatalogScope = true };

    private static async Task<Dictionary<string, string?>[]> QueryStockValuationAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var warehouseId = ParseGuid(query["warehouseId"].FirstOrDefault(), "warehouseId");
        var categoryId = ParseGuid(query["categoryId"].FirstOrDefault(), "categoryId");

        var qb = new SqlQueryBuilder("""
            select coalesce(c.name, 'Sem categoria'), p.sku, p.name, coalesce(u.code, 'UN'),
                   sum(b.quantity), sum(b.quantity * b.average_cost)
            from stock_balance b
            join active_product p on p.company_uuid = b.company_uuid and p.id = b.product_id
            join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
            left join active_product_category c on c.company_uuid = p.company_uuid and c.id = p.category_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where b.tenant_id =
            """).BindTenant(caller, "b.").Push(" and b.quantity > 0");

        if (warehouseId.HasValue) qb.Push(" and b.warehouse_id = ").Bind(warehouseId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (categoryId.HasValue)
        {
            qb.Push(" and p.category_id in ");
            ProductsEndpoints.PushSubcategoriesSql(qb, caller, categoryId.Value);
        }
        qb.Push(" group by c.name, p.id, p.sku, p.name, u.code order by c.name nulls last, p.name limit 20000");

        var rows = new List<Dictionary<string, string?>>();
        var cmd = conn.Sql(qb.Sql);
        await using var r = await cmd.ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var qty = r.GetDecimal(4);
            var tot = FinanceLedgerService.Scale2(r.GetDecimal(5));
            var avg = qty > 0m ? Math.Round(tot / qty, 4, MidpointRounding.AwayFromZero) : 0m;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["group"] = r.GetString(0),
                ["sku"] = r.GetString(1),
                ["name"] = r.GetString(2),
                ["unit"] = r.GetString(3),
                ["quantity"] = Qty(qty),
                ["averageCost"] = avg.ToString("F4", CultureInfo.InvariantCulture),
                ["total"] = Money(tot)
            });
        }
        return [.. rows];
    }
}
