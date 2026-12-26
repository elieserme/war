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
    private static ReportCatalogEntry DefineAbcCurve() =>
        new("abc-curve", "Curva ABC", "Produtos por faturamento, quantidade ou margem, nas classes A, B e C.", "reports.sales", "landscape",
        [
            new("rank", "#", "integer"),
            new("sku", "SKU", "text"),
            new("name", "Produto", "text"),
            new("quantity", "Quantidade", "quantity", Total: true),
            new("revenue", "Faturamento", "money", Total: true),
            new("margin", "Margem", "money", Total: true),
            new("percent", "%", "percent"),
            new("cumulative", "% acumulado", "percent"),
            new("abcClass", "Classe", "text")
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("criterion", "Critério", "enum", false, "revenue", ["revenue", "quantity", "margin"]),
            new("storeId", "Loja", "uuid"),
            new("categoryId", "Categoria", "uuid"),
            new("thresholdA", "Limite A (%)", "decimal", false, "80"),
            new("thresholdB", "Limite B (%)", "decimal", false, "95"),
            new("includeZero", "Incluir sem venda", "boolean", false, "false")
        ], "curva-abc") { RequiresCatalogScope = true };

    private static async Task<ReportQueryResult> QueryAbcCurveAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] allColumns, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var criterion = (query["criterion"].FirstOrDefault() ?? "revenue").Trim().ToLowerInvariant();
        if (criterion is not ("revenue" or "quantity" or "margin"))
            throw ProblemException.Invalid("criterion", "Use revenue, quantity ou margin.");

        var canCost = caller.Can(ProductsEndpoints.ViewCostPermission);
        if (criterion == "margin" && !canCost)
            throw ProblemException.Forbidden("forbidden", "Permissão necessária: products.view_cost");

        var thresholdA = ParseDecimal(query["thresholdA"].FirstOrDefault(), "thresholdA", 80m);
        var thresholdB = ParseDecimal(query["thresholdB"].FirstOrDefault(), "thresholdB", 95m);
        if (thresholdA <= 0m || thresholdA > thresholdB || thresholdB > 100m)
            throw ProblemException.Invalid("thresholdB", "Use 0 < thresholdA <= thresholdB <= 100.");

        var storeId = ParseGuid(query["storeId"].FirstOrDefault(), "storeId");
        if (storeId.HasValue) caller.RequireStoreAccess(storeId.Value);
        var categoryId = ParseGuid(query["categoryId"].FirstOrDefault(), "categoryId");
        var includeZero = ParseBool(query["includeZero"].FirstOrDefault(), "includeZero", defaultValue: false);

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();

        var qb = new SqlQueryBuilder("""
            select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount),
                   sum(i.total - i.apportioned_discount - i.quantity * i.unit_cost)
            from active_sales_order o
            join active_sales_order_item i on i.company_uuid = o.company_uuid and i.sales_order_id = o.id
            join active_product p on p.company_uuid = i.company_uuid and p.id = i.product_id
            where o.tenant_id =
            """).BindTenant(caller, "o.")
              .Push(" and o.status = 'completed' and o.completed_at >= ").Bind(startTs)
              .Push(" and o.completed_at < ").Bind(endTs);

        if (storeId.HasValue) qb.Push(" and o.store_id = ").Bind(storeId.Value);
        else if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (!caller.Can(SalesViewAllPermission)) qb.Push(" and o.seller_id = ").Bind(caller.UserId);
        if (categoryId.HasValue)
        {
            qb.Push(" and p.category_id in ");
            ProductsEndpoints.PushSubcategoriesSql(qb, caller, categoryId.Value);
        }
        qb.Push(" group by p.id, p.sku, p.name");

        var items = new List<(Guid Id, string Sku, string Name, decimal Qty, decimal Rev, decimal Margin)>();
        var seen = new HashSet<Guid>();
        await using (var r = await conn.Sql(qb.Sql).ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
            {
                var pid = r.GetGuid(0);
                seen.Add(pid);
                items.Add((pid, r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4), FinanceLedgerService.Scale2(r.GetDecimal(5))));
            }
        }

        if (includeZero)
        {
            var zeroQb = new SqlQueryBuilder("select p.id, p.sku, p.name from active_product p where p.tenant_id = ")
                .BindTenant(caller, "p.").Push(" and p.active");
            if (categoryId.HasValue)
            {
                zeroQb.Push(" and p.category_id in ");
                ProductsEndpoints.PushSubcategoriesSql(zeroQb, caller, categoryId.Value);
            }
            var zcmd = conn.Sql(zeroQb.Sql);
            await using var zr = await zcmd.ExecuteReaderAsync([.. zeroQb.Parameters], cancellationToken: ct);
            while (await zr.ReadAsync(ct))
            {
                var pid = zr.GetGuid(0);
                if (seen.Add(pid))
                    items.Add((pid, zr.GetString(1), zr.GetString(2), 0m, 0m, 0m));
            }
        }

        decimal Metric((Guid Id, string Sku, string Name, decimal Qty, decimal Rev, decimal Margin) x) => criterion switch
        {
            "quantity" => x.Qty,
            "margin" => x.Margin,
            _ => x.Rev
        };

        items = items.OrderByDescending(Metric).ThenByDescending(x => x.Qty).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var total = items.Sum(Metric);
        var lastNonZero = Math.Max(items.Count - 1, 0);
        while (lastNonZero > 0 && Metric(items[lastNonZero]) == 0m) lastNonZero--;

        var aCount = 0;
        var aSum = 0m;
        var cumulative = 0m;
        var rows = new List<Dictionary<string, string?>>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var val = Metric(it);
            var pct = total == 0m || i > lastNonZero
                ? 0m
                : i == lastNonZero
                    ? Math.Round(100m - cumulative, 2, MidpointRounding.AwayFromZero)
                    : Math.Round((val * 100m) / total, 2, MidpointRounding.AwayFromZero);
            cumulative = Math.Round(cumulative + pct, 2, MidpointRounding.AwayFromZero);
            var abc = val == 0m ? "C" : (i == 0 || cumulative <= thresholdA ? "A" : cumulative <= thresholdB ? "B" : "C");
            if (abc == "A")
            {
                aCount++;
                aSum += val;
            }

            var row = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["rank"] = (i + 1).ToString(CultureInfo.InvariantCulture),
                ["sku"] = it.Sku,
                ["name"] = it.Name,
                ["quantity"] = Qty(it.Qty),
                ["revenue"] = Money(it.Rev),
                ["percent"] = pct.ToString("0.00", CultureInfo.InvariantCulture),
                ["cumulative"] = cumulative.ToString("0.00", CultureInfo.InvariantCulture),
                ["abcClass"] = abc
            };
            if (canCost) row["margin"] = Money(it.Margin);
            rows.Add(row);
        }

        var criterionLabel = criterion switch
        {
            "quantity" => "quantidade",
            "margin" => "margem",
            _ => "faturamento"
        };
        var filters = new List<string>
        {
            $"Período: {Cells.Day(from)} a {Cells.Day(to)}",
            $"Critério: {criterionLabel}"
        };
        var notes = new List<string>();
        if (items.Count > 0 && aCount > 0)
        {
            var noun = aCount == 1 ? "produto" : "produtos";
            notes.Add($"Classe A: {aCount} {noun} ({Cells.Share(aCount, items.Count)} dos itens, {Cells.Share(aSum, total)} do valor)");
        }

        var cols = canCost ? allColumns : allColumns.Where(c => c.Key != "margin").ToArray();
        return new(cols, [.. rows], filters, notes);
    }
}
