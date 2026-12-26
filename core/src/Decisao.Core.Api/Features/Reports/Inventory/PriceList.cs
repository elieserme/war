using System.Buffers;
using System.Globalization;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefinePriceList() =>
        new("price-list", "Lista de preços", "Preços de venda e promocionais por categoria.", "products.read", "portrait",
        [
            new("group", "Categoria", "text"),
            new("sku", "SKU", "text"),
            new("barcode", "Código de barras", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("salePrice", "Preço", "money"),
            new("promoPrice", "Promoção", "money"),
            new("available", "Disponível", "quantity"),
            new("cost", "Custo médio", "money"),
            new("margin", "Margem %", "percent")
        ], SupportedFormats,
        [
            new("categoryId", "Categoria", "uuid"),
            new("brandId", "Marca", "uuid"),
            new("kind", "Tipo", "enum", false, "all", ["product", "service", "all"]),
            new("activeOnly", "Somente ativos", "boolean", false, "true"),
            new("withStock", "Com estoque", "boolean", false, "false"),
            new("storeId", "Loja (estoque)", "uuid"),
            new("withCost", "Com custo", "boolean", false, "false"),
            new("orderBy", "Ordem", "enum", false, "name", ["name", "sku", "category"])
        ], "lista-de-precos") { RequiresCatalogScope = true };

    private static async Task<ReportQueryResult> QueryPriceListAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] allColumns, IQueryCollection query, CancellationToken ct)
    {
        var categoryId = ParseGuid(query["categoryId"].FirstOrDefault(), "categoryId");
        var brandId = ParseGuid(query["brandId"].FirstOrDefault(), "brandId");
        var storeId = ParseGuid(query["storeId"].FirstOrDefault(), "storeId");
        if (storeId.HasValue) caller.RequireStoreAccess(storeId.Value);

        var kind = (query["kind"].FirstOrDefault() ?? "all").Trim().ToLowerInvariant();
        if (kind is not ("all" or "product" or "service"))
            throw ProblemException.Invalid("kind", "Use all, product ou service.");

        var activeOnly = ParseBool(query["activeOnly"].FirstOrDefault(), "activeOnly", defaultValue: true);
        var withStock = ParseBool(query["withStock"].FirstOrDefault(), "withStock", defaultValue: false);
        var withCost = ParseBool(query["withCost"].FirstOrDefault(), "withCost", defaultValue: false)
            && caller.Can(ProductsEndpoints.ViewCostPermission);
        var orderBy = (query["orderBy"].FirstOrDefault() ?? "name").Trim().ToLowerInvariant();
        var orderCol = orderBy == "sku" ? "p.sku" : "p.name";

        var qb = new SqlQueryBuilder("""
            select coalesce(c.name, 'Sem categoria'), p.sku, p.barcode, p.name, coalesce(u.code, 'UN'),
                   p.sale_price,
                   case when p.promo_price is not null
                         and (p.promo_starts_at is null or p.promo_starts_at <= now())
                         and (p.promo_ends_at is null or p.promo_ends_at > now())
                        then p.promo_price else p.sale_price end,
                   p.kind, p.average_cost, p.id
            from active_product p
            left join active_product_category c on c.company_uuid = p.company_uuid and c.id = p.category_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where p.tenant_id =
            """).BindTenant(caller, "p.");

        if (categoryId.HasValue)
        {
            qb.Push(" and p.category_id in ");
            ProductsEndpoints.PushSubcategoriesSql(qb, caller, categoryId.Value);
        }
        if (brandId.HasValue) qb.Push(" and p.brand_id = ").Bind(brandId.Value);
        if (kind != "all") qb.Push(" and p.kind = ").Bind(kind);
        if (activeOnly) qb.Push(" and p.active");
        qb.Push($" order by c.name is null, c.name, {orderCol} limit 20000");

        var availableByProduct = new Dictionary<Guid, decimal>();
        if (withStock)
        {
            var sqb = new SqlQueryBuilder("""
                select b.product_id, sum(b.quantity - b.reserved_quantity)
                from stock_balance b
                join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
                where b.tenant_id =
                """).BindTenant(caller, "b.");
            if (storeId.HasValue) sqb.Push(" and w.store_id = ").Bind(storeId.Value);
            else if (caller.HasStoreRestriction) sqb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            sqb.Push(" group by b.product_id");

            var scmd = conn.Sql(sqb.Sql);
            await using var sr = await scmd.ExecuteReaderAsync([.. sqb.Parameters], cancellationToken: ct);
            while (await sr.ReadAsync(ct))
                availableByProduct[sr.GetGuid(0)] = sr.GetDecimal(1);
        }

        var rows = new List<Dictionary<string, string?>>();
        await using (var r = await conn.Sql(qb.Sql).ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
            {
                var salePrice = r.GetDecimal(5);
                var activePrice = r.GetDecimal(6);
                var prodKind = r.GetString(7);
                var avgCost = r.GetDecimal(8);
                var pid = r.GetGuid(9);

                var row = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["group"] = r.GetString(0),
                    ["sku"] = r.GetString(1),
                    ["barcode"] = r.IsDBNull(2) ? null : r.GetString(2),
                    ["name"] = r.GetString(3),
                    ["unit"] = r.GetString(4),
                    ["salePrice"] = Money(salePrice),
                    ["promoPrice"] = activePrice != salePrice ? Money(activePrice) : null
                };

                if (withStock)
                    row["available"] = prodKind == "service" ? null : Qty(availableByProduct.GetValueOrDefault(pid, 0m));

                if (withCost)
                {
                    row["cost"] = Money(avgCost);
                    row["margin"] = activePrice != 0m ? Percent(activePrice - avgCost, activePrice) : null;
                }

                rows.Add(row);
            }
        }

        var filters = new List<string>();
        if (categoryId.HasValue)
        {
            var catCmd = conn.Sql("select name from active_product_category where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3");
            if (await catCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, categoryId.Value], ct) is string catName)
                filters.Add($"Categoria: {catName}");
        }

        var hidden = new HashSet<string>(StringComparer.Ordinal);
        if (!withStock) hidden.Add("available");
        if (!withCost) { hidden.Add("cost"); hidden.Add("margin"); }
        var cols = hidden.Count == 0 ? allColumns : allColumns.Where(c => !hidden.Contains(c.Key)).ToArray();
        var extraTotals = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["count"] = rows.Count.ToString(CultureInfo.InvariantCulture)
        };
        return new(cols, [.. rows], filters, null, extraTotals);
    }
}
