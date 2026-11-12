using Decisao.Api.Common.Problems;
using static Decisao.Api.Features.Reports.ReportCatalog;

namespace Decisao.Api.Features.Reports;

/// <summary>The reports of products and stock</summary>
public static class StockReports
{
    /// <summary>
    /// The products by category with the price in force; with withStock, what is available
    /// in the store; with withCost (products.view_cost), the average cost and the margin over
    /// the price
    /// </summary>
    public static async Task<ReportData> PriceList(ReportContext c)
    {
        c.Filter("Categoria", await c.NameOf("product_category", "categoryId"));
        c.Filter("Marca", await c.NameOf("brand", "brandId"));
        var store = await c.NameOf("store", "storeId");
        var withStock = c.Flag("withStock");
        var withCost = c.Flag("withCost") && c.Can(ViewCost);
        if (withStock)
        {
            c.Filter("Estoque", store ?? "todas as lojas");
        }
        var kind = c.StringOr("kind", "all");
        string? kindArg = null;
        if (kind != "all")
        {
            kindArg = kind;
            c.Filter("Tipo", kind == "service" ? "serviços" : "produtos");
        }
        var sql = c.Sql("""
            select c.name, p.sku, p.barcode, p.name, u.code, p.sale_price,
            case when p.promo_price is not null and (p.promo_starts_at is null or p.promo_starts_at <= now())
                and (p.promo_ends_at is null or p.promo_ends_at > now()) then p.promo_price else p.sale_price end,
            p.kind, p.average_cost, p.id
            from product p left join product_category c on c.id = p.category_id left join unit u on u.id = p.unit_id
            where p.tenant_id = $1
            """);
        sql.And("p.category_id = any(?)", await c.Categories()).And("p.brand_id = ?", c.Uuid("brandId")).And("p.kind = ?", kindArg)
            .When(c.Flag("activeOnly"), "p.active");
        var order = c.StringOr("orderBy", "") == "sku" ? "p.sku" : "p.name";
        sql.Push($""" order by c.name is null, c.name collate "C", {order} collate "C" """);
        var found = await c.Rows(sql);
        var stock = withStock ? await Available(c, c.Uuid("storeId")) : [];
        var rows = new List<ReportRow>();
        foreach (var each in found)
        {
            decimal sale = Cells.Dec(each[5]), price = Cells.Dec(each[6]);
            var row = ReportRow.Of("group", Cells.StringOr(each[0], "Sem categoria"), "sku", each[1], "barcode", each[2],
                "name", each[3], "unit", each[4], "salePrice", sale, "promoPrice", price != sale ? price : null);
            if (withStock)
            {
                object? value = null;
                if ((string?)each[7] != "service")
                {
                    value = Cells.Uuid(each[9]) is { } id && stock.TryGetValue(id, out var v) ? v : 0m;
                }
                row["available"] = value;
            }
            if (withCost)
            {
                var hasCost = Cells.Number(each[8], out var cost);
                row["cost"] = hasCost ? cost : null;
                row["margin"] = price != 0 ? Cells.PercentOf(price - cost, price) : null;
            }
            rows.Add(row);
        }
        var hidden = new List<string>();
        if (!withStock)
        {
            hidden.Add("available");
        }
        if (!withCost)
        {
            hidden.AddRange(["cost", "margin"]);
        }
        return new ReportData(Without(c.Columns, [.. hidden]), rows);
    }

    /// <summary>Physical less reserved, in the warehouses of the store (or all)</summary>
    private static async Task<Dictionary<Guid, decimal>> Available(ReportContext c, Guid? store)
    {
        var sql = c.Sql("""
            select b.product_id, sum(b.quantity - b.reserved_quantity) from stock_balance b
            join warehouse w on w.id = b.warehouse_id where b.tenant_id = $1
            """);
        sql.And("w.store_id = ?", store).Push(" group by b.product_id");
        var available = new Dictionary<Guid, decimal>();
        foreach (var r in await c.Rows(sql))
        {
            if (Cells.Uuid(r[0]) is { } id)
            {
                available[id] = Cells.Dec(r[1]);
            }
        }
        return available;
    }

    /// <summary>By product and warehouse, the physical, reserved and available quantities against the minimum</summary>
    public static async Task<ReportData> Position(ReportContext c)
    {
        c.Filter("Depósito", await c.NameOf("warehouse", "warehouseId"));
        c.Filter("Categoria", await c.NameOf("product_category", "categoryId"));
        if (c.Flag("belowMin"))
        {
            c.Filter("Situação", "abaixo do mínimo");
        }
        var sql = c.Sql("""
            select p.sku, p.name, u.code, w.name, b.quantity, b.reserved_quantity, p.min_stock, p.location
            from stock_balance b join product p on p.id = b.product_id join warehouse w on w.id = b.warehouse_id
            left join unit u on u.id = p.unit_id where b.tenant_id = $1
            """);
        sql.And("b.warehouse_id = ?", c.Uuid("warehouseId")).And("p.category_id = any(?)", await c.Categories())
            .When(c.Flag("nonZero"), "b.quantity <> 0")
            .When(c.Flag("belowMin"), "p.min_stock > 0 and b.quantity - b.reserved_quantity < p.min_stock")
            .Push(" order by p.name, w.name");
        var rows = (await c.Rows(sql)).Select(each =>
        {
            decimal quantity = Cells.Dec(each[4]), reserved = Cells.Dec(each[5]);
            return ReportRow.Of("sku", each[0], "name", each[1], "unit", each[2], "warehouse", each[3], "quantity", quantity,
                "reserved", reserved, "available", quantity - reserved, "minStock", each[6], "location", each[7]);
        }).ToList();
        return new ReportData(c.Columns, rows);
    }

    /// <summary>
    /// Quantity × average cost by product, with subtotals by category and the total. Being all
    /// cost, it needs products.view_cost too
    /// </summary>
    public static async Task<ReportData> Valuation(ReportContext c)
    {
        c.Filter("Depósito", await c.NameOf("warehouse", "warehouseId"));
        c.Filter("Categoria", await c.NameOf("product_category", "categoryId"));
        // The cost of each warehouse's balance, so a product in two warehouses has their mean
        var sql = c.Sql("""
            select c.name, p.sku, p.name, u.code, sum(b.quantity), sum(b.quantity * b.average_cost)
            from stock_balance b join product p on p.id = b.product_id
            left join product_category c on c.id = p.category_id left join unit u on u.id = p.unit_id
            where b.tenant_id = $1 and b.quantity > 0
            """);
        sql.And("b.warehouse_id = ?", c.Uuid("warehouseId")).And("p.category_id = any(?)", await c.Categories())
            .Push(" group by c.name, p.id, p.sku, p.name, u.code order by c.name nulls last, p.name");
        var rows = (await c.Rows(sql)).Select(each =>
        {
            var quantity = Cells.Dec(each[4]);
            var total = Cells.Fix(Cells.Dec(each[5]), 2);
            return ReportRow.Of("group", Cells.StringOr(each[0], "Sem categoria"), "sku", each[1], "name", each[2], "unit", each[3],
                "quantity", quantity, "averageCost", Cells.Fix(total / quantity, 4), "total", total);
        }).ToList();
        return new ReportData(c.Columns, rows);
    }

    /// <summary>The table of each source type, for the code of its document</summary>
    private static readonly string[] Documents = ["sales_order", "purchase_receipt", "service_order", "stock_transfer", "inventory_count"];

    /// <summary>
    /// The kardex: by product and warehouse, the balance before the period, each movement with
    /// its document and the balance after it, and the balance at the end
    /// </summary>
    public static async Task<ReportData> Movements(ReportContext c)
    {
        c.Filter("Produto", await c.NameOf("product", "productId"));
        c.Filter("Depósito", await c.NameOf("warehouse", "warehouseId"));
        c.Filter("Motivo", Label("stockMovementReason", c.String("reason")));
        var cost = c.Can(ViewCost);
        // 0 product, 1 warehouse, 2 direction, 3 reason, 4 quantity, 5 balance, 6 cost,
        // 7 source type, 8 source, 9 notes, 10 at, 11-13 names
        var sql = c.Sql("""
            select m.product_id, m.warehouse_id, m.direction, m.reason, m.quantity, m.balance_after,
            m.average_cost_after, m.source_type, m.source_id, m.notes, m.occurred_at, p.sku, p.name, w.name
            from stock_movement m join product p on p.id = m.product_id join warehouse w on w.id = m.warehouse_id
            where m.tenant_id = $1
            """);
        sql.And("m.product_id = ?", c.Uuid("productId")).And("m.warehouse_id = ?", c.Uuid("warehouseId"))
            .And("m.reason = ?", c.String("reason")).And("m.occurred_at >= ?", c.Start).And("m.occurred_at < ?", c.End)
            .Push(" order by p.name, w.name, m.occurred_at, m.id");
        var found = await c.Rows(sql);
        var codes = new Dictionary<string, string>();
        foreach (var table in Documents)
        {
            var ids = found.Where(f => (string?)f[7] == table).Select(f => Cells.Uuid(f[8])).OfType<Guid>().Distinct().ToArray();
            if (ids.Length == 0)
            {
                continue;
            }
            var query = c.Sql($"select id, code from {table} where tenant_id = $1 and id = any(").Value(ids).Push(")");
            foreach (var r in await c.Rows(query))
            {
                if (Cells.Uuid(r[0]) is { } id && r[1] is string code)
                {
                    codes[table + "/" + id] = code;
                }
            }
        }
        var before = c.Sql("""
            select distinct on (product_id, warehouse_id) product_id, warehouse_id, balance_after
            from stock_movement where tenant_id = $1
            """);
        before.And("occurred_at < ?", c.Start).And("product_id = ?", c.Uuid("productId")).And("warehouse_id = ?", c.Uuid("warehouseId"))
            .Push(" order by product_id, warehouse_id, occurred_at desc, id desc");
        var opening = (await c.Rows(before)).ToDictionary(r => Cells.Text(r[0]) + "/" + Cells.Text(r[1]), r => Cells.Dec(r[2]));
        var rows = new List<ReportRow>();
        string? current = null;
        ReportRow? last = null;
        foreach (var each in found)
        {
            var key = Cells.Text(each[0]) + "/" + Cells.Text(each[1]);
            var group = $"{Cells.Text(each[11])} — {Cells.Text(each[12])} · {Cells.Text(each[13])}";
            if (current != group)
            {
                Closing(rows, last);
                last = null;
                current = group;
                rows.Add(ReportRow.Of("group", group, "reason", "Saldo inicial", "balance", opening.GetValueOrDefault(key, 0m)));
            }
            var input = (string?)each[2] == "in";
            var row = ReportRow.Of("group", group, "occurredAt", each[10], "reason", LabelOf("stockMovementReason", each[3]),
                "document", codes.GetValueOrDefault(Cells.Text(each[7]) + "/" + Cells.Text(each[8])), "notes", each[9],
                "in", input ? each[4] : null, "out", input ? null : each[4], "balance", each[5]);
            if (cost)
            {
                row["averageCost"] = each[6];
            }
            if (last is not null)
            {
                rows.Add(last);
            }
            last = row;
        }
        Closing(rows, last);
        return new ReportData(cost ? c.Columns : Without(c.Columns, "averageCost"), rows);
    }

    /// <summary>The last movement of a group, then its final balance</summary>
    private static void Closing(List<ReportRow> rows, ReportRow? last)
    {
        if (last is null)
        {
            return;
        }
        rows.Add(last);
        rows.Add(ReportRow.Of("group", last["group"], "reason", "Saldo final", "balance", last["balance"]));
    }

    /// <summary>
    /// The products whose available quantity is below the minimum, with the suggested purchase
    /// up to the maximum (or the minimum, without one)
    /// </summary>
    public static async Task<ReportData> Low(ReportContext c)
    {
        c.Filter("Depósito", await c.NameOf("warehouse", "warehouseId"));
        // Products without a balance have nothing available
        var sql = c.Sql("""
            select p.sku, p.name, u.code, p.min_stock, p.max_stock, coalesce((select sum(b.quantity - b.reserved_quantity)
            from stock_balance b where b.tenant_id = $1 and b.product_id = p.id
            """);
        sql.And("b.warehouse_id = ?", c.Uuid("warehouseId")).Push("""
            ), 0) from product p left join unit u on u.id = p.unit_id
            where p.tenant_id = $1 and p.active and p.controls_stock and p.kind = 'product' and p.min_stock > 0 order by p.name
            """);
        var rows = new List<ReportRow>();
        foreach (var each in await c.Rows(sql))
        {
            decimal min = Cells.Dec(each[3]), available = Cells.Dec(each[5]);
            if (available >= min)
            {
                continue;
            }
            var target = Cells.Number(each[4], out var max) ? max : min;
            rows.Add(ReportRow.Of("sku", each[0], "name", each[1], "unit", each[2], "available", available, "minStock", min,
                "maxStock", each[4], "suggestion", Math.Max(target - available, 0m)));
        }
        return new ReportData(c.Columns, rows);
    }

    /// <summary>
    /// The items of an inventory with a blank space for the quantity counted by hand. The
    /// expected quantity is not printed, so the count is blind
    /// </summary>
    public static async Task<ReportData> CountSheet(ReportContext c)
    {
        var sql = c.Sql("""
            select c.id, c.code, w.name from inventory_count c left join warehouse w on w.id = c.warehouse_id
            where c.tenant_id = $1 and c.id =
            """).Push(" ").Value(c.Uuid("countId")!.Value);
        var found = await c.Rows(sql);
        if (found.Count == 0)
        {
            throw Problem.NotFound().ToException();
        }
        var count = found[0];
        c.Filter("Inventário", count[1] as string);
        c.Filter("Depósito", count[2] as string);
        var items = c.Sql("""
            select p.sku, p.barcode, p.name, u.code, p.location from inventory_count_item i
            join product p on p.id = i.product_id left join unit u on u.id = p.unit_id
            where i.tenant_id = $1 and i.inventory_count_id =
            """).Push(" ").Value(count[0]!).Push(" order by p.location nulls last, p.name");
        var rows = (await c.Rows(items)).Select(each => ReportRow.Of("sku", each[0], "barcode", each[1], "name", each[2],
            "unit", each[3], "location", each[4], "counted", "_______________")).ToList();
        return new ReportData(c.Columns, rows);
    }
}
