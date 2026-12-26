using System.Buffers;
using System.Globalization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineSalesSummary() =>
        new("sales", "Vendas", "Vendas concluídas agregadas por dia, produto, vendedor e outros.", "reports.sales", "landscape",
        [
            new("label", "Descrição", "text"),
            new("count", "Vendas", "integer", Total: true),
            new("quantity", "Quantidade", "quantity"),
            new("total", "Total", "money", Total: true),
            new("cost", "Custo", "money", Total: true),
            new("margin", "Margem", "money", Total: true),
            new("marginPercent", "Margem %", "percent")
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("groupBy", "Agrupar por", "enum", false, "day", ["day", "product", "category", "seller", "customer", "payment_method"]),
            new("storeId", "Loja", "uuid")
        ], "vendas") { RequiresCatalogScope = true };

    private static async Task<(ReportColumnDef[], Dictionary<string, string?>[])> QuerySalesAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] allColumns, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var groupBy = (query["groupBy"].FirstOrDefault() ?? "day").Trim().ToLowerInvariant();
        if (groupBy is not ("day" or "product" or "category" or "seller" or "customer" or "payment_method"))
            throw ProblemException.Invalid("groupBy", "Use day, product, category, seller, customer ou payment_method.");

        var storeId = ParseGuid(query["storeId"].FirstOrDefault(), "storeId");
        if (storeId.HasValue) caller.RequireStoreAccess(storeId.Value);

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var showCost = caller.Can(ProductsEndpoints.ViewCostPermission) && groupBy != "payment_method";

        void AppendSalesScope(SqlQueryBuilder qb)
        {
            qb.Push(" and o.completed_at >= ").Bind(startTs).Push(" and o.completed_at < ").Bind(endTs);
            if (storeId.HasValue) qb.Push(" and o.store_id = ").Bind(storeId.Value);
            else if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            if (!caller.Can(SalesViewAllPermission)) qb.Push(" and o.seller_id = ").Bind(caller.UserId);
        }

        var lines = new List<(string Label, string SortKey, long Count, decimal? Qty, decimal Total, decimal? Cost)>();

        if (groupBy is "product" or "category")
        {
            var grpKey = groupBy == "product" ? "p.id, p.sku || ' — ' || p.name" : "c.id, coalesce(c.name, 'Sem categoria')";
            var qb = new SqlQueryBuilder($"""
                select {grpKey}, count(distinct o.id), sum(i.quantity),
                       sum(i.total - i.apportioned_discount), sum(i.quantity * i.unit_cost)
                from active_sales_order o
                join active_sales_order_item i on i.company_uuid = o.company_uuid and i.sales_order_id = o.id
                join active_product p on p.company_uuid = i.company_uuid and p.id = i.product_id
                left join active_product_category c on c.company_uuid = p.company_uuid and c.id = p.category_id
                where o.tenant_id =
                """).BindTenant(caller, "o.").Push(" and o.status = 'completed'");
            AppendSalesScope(qb);
            qb.Push(" group by " + grpKey);

            var cmd = conn.Sql(qb.Sql);
            await using var r = await cmd.ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                lines.Add((r.GetString(1), r.GetString(1), r.GetInt64(2), r.GetDecimal(3), r.GetDecimal(4), FinanceLedgerService.Scale2(r.GetDecimal(5))));
        }
        else if (groupBy == "payment_method")
        {
            var qb = new SqlQueryBuilder("""
                select m.id, m.name, count(distinct o.id), sum(pay.amount)
                from active_sales_order o
                join active_sales_order_payment pay on pay.company_uuid = o.company_uuid and pay.sales_order_id = o.id
                join active_payment_method m on m.company_uuid = pay.company_uuid and m.id = pay.payment_method_id
                where o.tenant_id =
                """).BindTenant(caller, "o.").Push(" and o.status = 'completed'");
            AppendSalesScope(qb);
            qb.Push(" group by m.id, m.name");

            var cmd = conn.Sql(qb.Sql);
            await using var r = await cmd.ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                lines.Add((r.GetString(1), r.GetString(1), r.GetInt64(2), null, r.GetDecimal(3), null));
        }
        else
        {
            var qb = new SqlQueryBuilder("""
                select o.completed_at, o.seller_id, coalesce(u.name, 'Sem vendedor'),
                       coalesce(nullif(o.customer_name, ''), 'Consumidor final'), o.total, o.total_cost
                from active_sales_order o
                left join custom_user u on u.id = o.seller_id
                where o.tenant_id =
                """).BindTenant(caller, "o.").Push(" and o.status = 'completed'");
            AppendSalesScope(qb);

            var agg = new Dictionary<string, (string Label, long Count, decimal Total, decimal Cost)>(StringComparer.Ordinal);
            var cmd = conn.Sql(qb.Sql);
            await using var r = await cmd.ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var day = DateOnly.FromDateTime(r.GetFieldValue<DateTimeOffset>(0).UtcDateTime);
                var dayStr = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var (k, label) = groupBy switch
                {
                    "seller" => (r.IsDBNull(1) ? "" : r.GetGuid(1).ToString(), r.GetString(2)),
                    "customer" => (r.GetString(3), r.GetString(3)),
                    _ => (dayStr, dayStr)
                };

                var cur = agg.TryGetValue(k, out var existing) ? existing : (label, 0L, 0m, 0m);
                agg[k] = (cur.Item1, cur.Item2 + 1, cur.Item3 + r.GetDecimal(4), cur.Item4 + r.GetDecimal(5));
            }

            foreach (var (k, v) in agg)
                lines.Add((v.Label, k, v.Count, null, v.Total, v.Cost));
        }

        lines = groupBy == "day"
            ? lines.OrderBy(l => l.SortKey, StringComparer.Ordinal).ToList()
            : lines.OrderByDescending(l => l.Total).ToList();

        var rows = new List<Dictionary<string, string?>>(lines.Count);
        foreach (var l in lines)
        {
            var row = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["label"] = l.Label,
                ["count"] = l.Count.ToString(CultureInfo.InvariantCulture),
                ["quantity"] = l.Qty.HasValue ? Qty(l.Qty.Value) : null,
                ["total"] = Money(l.Total)
            };
            if (showCost && l.Cost.HasValue)
            {
                var margin = l.Total - l.Cost.Value;
                row["cost"] = Money(l.Cost.Value);
                row["margin"] = Money(margin);
                row["marginPercent"] = l.Total != 0m ? Percent(margin, l.Total) : null;
            }
            rows.Add(row);
        }

        var title = groupBy switch
        {
            "product" => "Produto",
            "category" => "Categoria",
            "seller" => "Vendedor",
            "customer" => "Cliente",
            "payment_method" => "Forma de pagamento",
            _ => "Dia"
        };
        var cols = (showCost ? allColumns : allColumns.Where(c => c.Key is not ("cost" or "margin" or "marginPercent")))
            .Select(c => c.Key == "label" ? c with { Label = title } : c)
            .ToArray();

        return (cols, [.. rows]);
    }
}
