using Decisao.Api.Core;
using Decisao.Api.Registers;
using Decisao.Api.Sales;
using Decisao.Api.Util;
using Microsoft.EntityFrameworkCore;
using static Decisao.Api.Reports.Report.Column;
using Param = Decisao.Api.Reports.Report.Param;

namespace Decisao.Api.Reports;

/// <summary>The catalog of 04 §12.2, in its order</summary>
public static class Reports
{
    public static readonly List<Report> All =
    [
        new PriceListReport(), new StockPositionReport(), new StockValuationReport(), new StockMovementsReport(),
        new LowStockReport(), new InventoryCountSheetReport(), new AbcCurveReport(), new SalesReport(), new SalesOrdersReport(),
        new CommissionsReport(), new ServiceOrdersReport(), new FinancialTitlesReport(), new CashFlowReport(), new DreReport(),
        new AgingReport(), new CashSessionReport(),
    ];

    public const string SalesViewAll = "sales.view_all";

    // Completed in the period, in the store; without sales.view_all, only the user's own sales
    public static async Task<Where> CompletedSales(Report.Context context, Where? where = null)
    {
        where ??= new Where();
        return where.And(true, "o.tenant_id = @tenant").And("o.completed_at >= ?", context.Start).And("o.completed_at < ?", context.End)
            .And("o.store_id = ?", context.Uuid("storeId"))
            .And("o.seller_id = ?", await context.Can(SalesViewAll) ? null : context.UserId);
    }
}

/// <summary>
/// Price list (04 §12.2): the products by category with the price in force; with
/// withStock, what is available in the store; with withCost (products.view_cost), the
/// average cost and the margin over the price.
/// </summary>
public sealed class PriceListReport() : Report("price-list", "Lista de preços", "Preços de venda e promocionais por categoria",
    "lista-de-precos", "products.read", false,
    [
        Of("sku", "SKU"), Of("barcode", "Código de barras"), Of("name", "Produto"), Of("unit", "Un."), Of("salePrice", "Preço", Money),
        Of("promoPrice", "Promoção", Money), Of("available", "Disponível", Quantity), Of("cost", "Custo médio", Money),
        Of("margin", "Margem %", Percent),
    ],
    Param.Of("categoryId", "Categoria", PUuid), Param.Of("brandId", "Marca", PUuid), Param.Choice("kind", "Tipo", "all", "product", "service", "all"),
    Param.Flag("activeOnly", "Somente ativos", true), Param.Flag("withStock", "Com estoque", false),
    Param.Of("storeId", "Loja (estoque)", PUuid), Param.Flag("withCost", "Com custo", false),
    Param.Choice("orderBy", "Ordem", "name", "name", "sku", "category"))
{
    public override bool Grouped => true;

    public override string GroupLabel => "Categoria";

    public override async Task<Data> Query(Context context)
    {
        context.Filter("Categoria", await context.NameOf("product_category", "categoryId"));
        context.Filter("Marca", await context.NameOf("brand", "brandId"));
        var store = await context.NameOf("store", "storeId");
        var withStock = context.Flag("withStock");
        var withCost = context.Flag("withCost") && await context.Can("products.view_cost");
        if (withStock)
        {
            context.Filter("Estoque", store ?? "todas as lojas");
        }
        var kind = context.String("kind");
        if (kind != "all")
        {
            context.Filter("Tipo", kind == "service" ? "serviços" : "produtos");
        }
        var products = context.Db.Set<Product>().AsNoTracking().IgnoreAutoIncludes().AsQueryable();
        if (context.Uuid("categoryId") is { } category)
        {
            var categories = await context.WithSubcategories(category);
            products = products.Where(p => p.CategoryId != null && categories.Contains(p.CategoryId.Value));
        }
        if (context.Uuid("brandId") is { } brand)
        {
            products = products.Where(p => p.BrandId == brand);
        }
        if (kind != "all")
        {
            products = products.Where(p => p.Kind == kind);
        }
        if (context.Flag("activeOnly"))
        {
            products = products.Where(p => p.Active);
        }
        var rows = await (
            from p in products
            join c in context.Db.Set<ProductCategory>() on p.CategoryId equals c.Id into cs
            from c in cs.DefaultIfEmpty()
            join u in context.Db.Set<Unit>() on p.UnitId equals u.Id into us
            from u in us.DefaultIfEmpty()
            select new { Product = p, Category = c == null ? null : c.Name, Unit = u == null ? null : u.Code }).ToListAsync();
        rows = rows.OrderBy(r => r.Category is null).ThenBy(r => r.Category, StringComparer.Ordinal)
            .ThenBy(r => context.String("orderBy") == "sku" ? r.Product.Sku : r.Product.Name, StringComparer.Ordinal).ToList();
        var available = withStock ? await Available(context, context.Uuid("storeId")) : [];
        var list = new List<Row>();
        foreach (var each in rows)
        {
            var product = each.Product;
            var price = SalesTotals.CurrentPrice(product);
            var row = RowOf("group", each.Category ?? "Sem categoria", "sku", product.Sku, "barcode", product.Barcode, "name", product.Name,
                "unit", each.Unit, "salePrice", product.SalePrice, "promoPrice", price == product.SalePrice ? null : price);
            if (withStock)
            {
                row["available"] = product.Kind == "service" ? null : available.GetValueOrDefault(product.Id, 0m);
            }
            if (withCost)
            {
                var cost = product.AverageCost ?? 0m;
                row["cost"] = product.AverageCost;
                row["margin"] = price == 0 ? null : Round((price - cost) * 100 / price, 2);
            }
            list.Add(row);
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
        return new Data(Without([.. hidden]), list);
    }

    // Physical less reserved, in the warehouses of the store (or all)
    public static async Task<Dictionary<Guid, decimal>> Available(Context context, Guid? storeId)
    {
        var where = new Where().And("w.store_id = ?", storeId);
        var rows = await context.Rows("select b.product_id, sum(b.quantity - b.reserved_quantity) from stock_balance b"
            + " join warehouse w on w.id = b.warehouse_id where b.tenant_id = @tenant" + where + " group by b.product_id", [.. where.Arguments]);
        return rows.ToDictionary(r => (Guid)r[0]!, r => (decimal)r[1]!);
    }
}

/// <summary>
/// Stock position (04 §12.2): by product and warehouse, the physical, reserved and
/// available quantities against the minimum.
/// </summary>
public sealed class StockPositionReport() : Report("stock-position", "Posição de estoque", "Físico, reservado e disponível por depósito",
    "posicao-de-estoque", "reports.stock", true,
    [
        Of("sku", "SKU"), Of("name", "Produto"), Of("unit", "Un."), Of("warehouse", "Depósito"), Of("quantity", "Físico", Quantity),
        Of("reserved", "Reservado", Quantity), Of("available", "Disponível", Quantity), Of("minStock", "Mínimo", Quantity),
        Of("location", "Localização"),
    ],
    Param.Of("warehouseId", "Depósito", PUuid), Param.Of("categoryId", "Categoria", PUuid), Param.Flag("nonZero", "Sem saldo zero", true),
    Param.Flag("belowMin", "Abaixo do mínimo", false))
{
    public override async Task<Data> Query(Context context)
    {
        context.Filter("Depósito", await context.NameOf("warehouse", "warehouseId"));
        context.Filter("Categoria", await context.NameOf("product_category", "categoryId"));
        if (context.Flag("belowMin"))
        {
            context.Filter("Situação", "abaixo do mínimo");
        }
        var where = new Where().And("b.warehouse_id = ?", context.Uuid("warehouseId"))
            .And("p.category_id = any(?)", context.Uuid("categoryId") is { } category ? (await context.WithSubcategories(category)).ToArray() : null)
            .And(context.Flag("nonZero"), "b.quantity <> 0")
            .And(context.Flag("belowMin"), "p.min_stock > 0 and b.quantity - b.reserved_quantity < p.min_stock");
        var rows = new List<Row>();
        foreach (var each in await context.Rows("select p.sku, p.name, u.code, w.name, b.quantity, b.reserved_quantity, p.min_stock,"
            + " p.location from stock_balance b join product p on p.id = b.product_id join warehouse w on w.id = b.warehouse_id"
            + " left join unit u on u.id = p.unit_id where b.tenant_id = @tenant" + where + " order by p.name, w.name", [.. where.Arguments]))
        {
            var quantity = (decimal)each[4]!;
            var reserved = (decimal)each[5]!;
            rows.Add(RowOf("sku", each[0], "name", each[1], "unit", each[2], "warehouse", each[3], "quantity", quantity, "reserved", reserved,
                "available", quantity - reserved, "minStock", each[6], "location", each[7]));
        }
        return new Data(Columns, rows);
    }
}

/// <summary>
/// Stock valuation (04 §12.2): quantity × average cost by product, with subtotals by
/// category and the total. Being all cost, it needs products.view_cost too.
/// </summary>
public sealed class StockValuationReport() : Report("stock-valuation", "Valorização do estoque", "Estoque ao custo médio, por categoria",
    "valorizacao-do-estoque", "reports.stock", false,
    [
        Of("sku", "SKU"), Of("name", "Produto"), Of("unit", "Un."), Of("quantity", "Quantidade", Quantity),
        Of("averageCost", "Custo médio", Money), MoneyOf("total", "Total"),
    ],
    Param.Of("warehouseId", "Depósito", PUuid), Param.Of("categoryId", "Categoria", PUuid))
{
    public override async Task<bool> Allowed(Current current) => await base.Allowed(current) && await current.Can("products.view_cost");

    public override bool Grouped => true;

    public override string GroupLabel => "Categoria";

    public override async Task<Data> Query(Context context)
    {
        context.Filter("Depósito", await context.NameOf("warehouse", "warehouseId"));
        context.Filter("Categoria", await context.NameOf("product_category", "categoryId"));
        var where = new Where().And("b.warehouse_id = ?", context.Uuid("warehouseId"))
            .And("p.category_id = any(?)", context.Uuid("categoryId") is { } category ? (await context.WithSubcategories(category)).ToArray() : null);
        var rows = new List<Row>();
        // The cost of each warehouse's balance, so a product in two warehouses has their mean
        foreach (var each in await context.Rows("select c.name, p.sku, p.name, u.code, sum(b.quantity), sum(b.quantity * b.average_cost)"
            + " from stock_balance b join product p on p.id = b.product_id left join product_category c on c.id = p.category_id"
            + " left join unit u on u.id = p.unit_id where b.tenant_id = @tenant and b.quantity > 0" + where
            + " group by c.name, p.id, p.sku, p.name, u.code order by c.name nulls last, p.name", [.. where.Arguments]))
        {
            var quantity = (decimal)each[4]!;
            var total = Round((decimal)each[5]!, 2);
            rows.Add(RowOf("group", each[0] ?? "Sem categoria", "sku", each[1], "name", each[2], "unit", each[3], "quantity", quantity,
                "averageCost", Round(total / quantity, 4), "total", total));
        }
        return new Data(Columns, rows);
    }
}

/// <summary>
/// Stock movements, the kardex (04 §12.2): by product and warehouse, the balance before
/// the period, each movement with its document and the balance after it, and the balance
/// at the end.
/// </summary>
public sealed class StockMovementsReport() : Report("stock-movements", "Movimentação de estoque (kardex)",
    "Saldo inicial, movimentos e saldo final", "movimentacao-de-estoque", "reports.stock", true,
    [
        Of("occurredAt", "Data", DateTime), Of("reason", "Motivo"), Of("document", "Documento"), Of("notes", "Observação"),
        Of("in", "Entrada", Quantity), Of("out", "Saída", Quantity), Of("balance", "Saldo", Quantity), Of("averageCost", "Custo médio", Money),
    ],
    Param.Of("productId", "Produto", PUuid), Param.Of("warehouseId", "Depósito", PUuid), Param.Need("dateFrom", "De", PDate),
    Param.Need("dateTo", "Até", PDate), Param.Enum("reason", "Motivo", false, "stockMovementReason"))
{
    // The table of each source type, for the code of its document
    private static readonly Dictionary<string, string> Documents = new()
    {
        ["sales_order"] = "sales_order",
        ["purchase_receipt"] = "purchase_receipt",
        ["service_order"] = "service_order",
        ["stock_transfer"] = "stock_transfer",
        ["inventory_count"] = "inventory_count",
    };

    public override bool Grouped => true;

    public override string GroupLabel => "Produto · depósito";

    public override async Task<Data> Query(Context context)
    {
        context.Filter("Produto", await context.NameOf("product", "productId"));
        context.Filter("Depósito", await context.NameOf("warehouse", "warehouseId"));
        context.Filter("Motivo", Enums.Label("stockMovementReason", context.String("reason")));
        var cost = await context.Can("products.view_cost");
        var where = new Where().And("m.product_id = ?", context.Uuid("productId")).And("m.warehouse_id = ?", context.Uuid("warehouseId"))
            .And("m.reason = ?", context.String("reason")).And("m.occurred_at >= ?", context.Start).And("m.occurred_at < ?", context.End);
        // 0 product, 1 warehouse, 2 direction, 3 reason, 4 quantity, 5 balance, 6 cost, 7 source type, 8 source, 9 notes, 10 at, 11-13 names
        var found = await context.Rows("select m.product_id, m.warehouse_id, m.direction, m.reason, m.quantity, m.balance_after,"
            + " m.average_cost_after, m.source_type, m.source_id, m.notes, m.occurred_at, p.sku, p.name, w.name from stock_movement m"
            + " join product p on p.id = m.product_id join warehouse w on w.id = m.warehouse_id where m.tenant_id = @tenant" + where
            + " order by p.name, w.name, m.occurred_at, m.id", [.. where.Arguments]);
        var documents = new Dictionary<string, string>();
        foreach (var group in found.Where(f => f[8] is not null && f[7] is string type && Documents.ContainsKey(type)).GroupBy(f => (string)f[7]!))
        {
            foreach (var row in await context.Rows($"select id, code from {Documents[group.Key]} where tenant_id = @tenant and id = any(@p0)",
                group.Select(f => (Guid)f[8]!).Distinct().ToArray()))
            {
                documents[group.Key + "/" + row[0]] = (string)row[1]!;
            }
        }
        var openingWhere = new Where().And("occurred_at < ?", context.Start).And("product_id = ?", context.Uuid("productId"))
            .And("warehouse_id = ?", context.Uuid("warehouseId"));
        var opening = (await context.Rows("select distinct on (product_id, warehouse_id) product_id, warehouse_id, balance_after"
                + " from stock_movement where tenant_id = @tenant" + openingWhere + " order by product_id, warehouse_id, occurred_at desc, id desc",
                [.. openingWhere.Arguments]))
            .ToDictionary(r => $"{r[0]}/{r[1]}", r => (decimal)r[2]!);
        var rows = new List<Row>();
        string? current = null;
        Row? last = null;
        foreach (var each in found)
        {
            var key = $"{each[0]}/{each[1]}";
            var label = $"{each[11]} — {each[12]} · {each[13]}";
            if (label != current)
            {
                Closing(rows, last);
                current = label;
                rows.Add(RowOf("group", label, "reason", "Saldo inicial", "balance", opening.GetValueOrDefault(key, 0m)));
            }
            var input = (string)each[2]! == "in";
            last = RowOf("group", label, "occurredAt", each[10], "reason", Enums.Label("stockMovementReason", (string?)each[3]), "document",
                documents.GetValueOrDefault($"{each[7]}/{each[8]}"), "notes", each[9], "in", input ? each[4] : null, "out", input ? null : each[4],
                "balance", each[5]);
            if (cost)
            {
                last["averageCost"] = each[6];
            }
            rows.Add(last);
        }
        Closing(rows, last);
        return new Data(cost ? Columns : Without("averageCost"), rows);
    }

    private static void Closing(List<Row> rows, Row? last)
    {
        if (last is not null)
        {
            rows.Add(RowOf("group", last["group"], "reason", "Saldo final", "balance", last["balance"]));
        }
    }
}

/// <summary>
/// Low stock (04 §12.2): the products whose available quantity is below the minimum, with
/// the suggested purchase up to the maximum (or the minimum, without one).
/// </summary>
public sealed class LowStockReport() : Report("low-stock", "Estoque baixo", "Abaixo do mínimo, com sugestão de compra", "estoque-baixo",
    "reports.stock", false,
    [
        Of("sku", "SKU"), Of("name", "Produto"), Of("unit", "Un."), Of("available", "Disponível", Quantity), Of("minStock", "Mínimo", Quantity),
        Of("maxStock", "Máximo", Quantity), Of("suggestion", "Comprar", Quantity),
    ],
    Param.Of("warehouseId", "Depósito", PUuid))
{
    public override async Task<Data> Query(Context context)
    {
        context.Filter("Depósito", await context.NameOf("warehouse", "warehouseId"));
        var where = new Where().And("b.warehouse_id = ?", context.Uuid("warehouseId"));
        var rows = new List<Row>();
        // Products without a balance have nothing available
        foreach (var each in await context.Rows("select p.sku, p.name, u.code, p.min_stock, p.max_stock, coalesce((select"
            + " sum(b.quantity - b.reserved_quantity) from stock_balance b where b.tenant_id = @tenant and b.product_id = p.id" + where + "), 0) from product p"
            + " left join unit u on u.id = p.unit_id where p.tenant_id = @tenant and p.active and p.controls_stock and p.kind = 'product' and p.min_stock > 0"
            + " order by p.name", [.. where.Arguments]))
        {
            var min = (decimal)each[3]!;
            var available = (decimal)each[5]!;
            if (available >= min)
            {
                continue;
            }
            var target = each[4] as decimal? ?? min;
            rows.Add(RowOf("sku", each[0], "name", each[1], "unit", each[2], "available", available, "minStock", min, "maxStock", each[4],
                "suggestion", Math.Max(target - available, 0m)));
        }
        return new Data(Columns, rows);
    }
}

/// <summary>
/// Count sheet (04 §12.2): the items of an inventory with a blank space for the quantity
/// counted by hand. The expected quantity is not printed, so the count is blind.
/// </summary>
public sealed class InventoryCountSheetReport() : Report("inventory-count-sheet", "Folha de contagem",
    "Itens do inventário para a contagem manual", "folha-de-contagem", "stock.inventory", false,
    [Of("sku", "SKU"), Of("barcode", "Código de barras"), Of("name", "Produto"), Of("unit", "Un."), Of("location", "Localização"), Of("counted", "Contado")],
    Param.Need("countId", "Inventário", PUuid))
{
    public override async Task<Data> Query(Context context)
    {
        var count = (await context.Rows("select c.id, c.code, w.name from inventory_count c left join warehouse w on w.id = c.warehouse_id"
            + " where c.tenant_id = @tenant and c.id = @p0", context.Uuid("countId"))).FirstOrDefault() ?? throw Problem.NotFound();
        context.Filter("Inventário", count[1]);
        context.Filter("Depósito", count[2]);
        var rows = new List<Row>();
        foreach (var each in await context.Rows("select p.sku, p.barcode, p.name, u.code, p.location from inventory_count_item i"
            + " join product p on p.id = i.product_id left join unit u on u.id = p.unit_id where i.tenant_id = @tenant and i.inventory_count_id = @p0"
            + " order by p.location nulls last, p.name", count[0]))
        {
            rows.Add(RowOf("sku", each[0], "barcode", each[1], "name", each[2], "unit", each[3], "location", each[4], "counted", "_______________"));
        }
        return new Data(Columns, rows);
    }
}

/// <summary>
/// ABC curve (04 §12.3): the products of the completed sales of the period by the
/// criterion, each with its share and the accumulated one, classified A up to thresholdA,
/// B up to thresholdB and C after. The last product takes the rounding so the accumulated
/// closes at 100,00%.
/// </summary>
public sealed class AbcCurveReport() : Report("abc-curve", "Curva ABC", "Produtos por faturamento, quantidade ou margem, nas classes A, B e C",
    "curva-abc", "reports.sales", true,
    [
        Of("rank", "#", Integer), Of("sku", "SKU"), Of("name", "Produto"), Summed("quantity", "Quantidade", Quantity),
        MoneyOf("revenue", "Faturamento"), MoneyOf("margin", "Margem"), Of("percent", "%", Percent), Of("cumulative", "% acumulado", Percent),
        Of("abcClass", "Classe"),
    ],
    Param.Need("dateFrom", "De", PDate), Param.Need("dateTo", "Até", PDate), Param.Choice("criterion", "Critério", "revenue", "revenue", "quantity", "margin"),
    Param.Of("storeId", "Loja", PUuid), Param.Of("categoryId", "Categoria", PUuid), Param.Number("thresholdA", "Limite A (%)", "80"),
    Param.Number("thresholdB", "Limite B (%)", "95"), Param.Flag("includeZero", "Incluir sem venda", false))
{
    private sealed record Sold(Guid ProductId, string? Sku, string? Name, decimal Quantity, decimal Revenue, decimal Margin)
    {
        public decimal By(string criterion) => criterion switch
        {
            "quantity" => Quantity,
            "margin" => Margin,
            _ => Revenue,
        };
    }

    public override async Task<Data> Query(Context context)
    {
        var criterion = context.String("criterion")!;
        var cost = await context.Can("products.view_cost");
        if (criterion == "margin" && !cost)
        {
            throw Problem.Forbidden("forbidden", "Permissão necessária: products.view_cost");
        }
        var limitA = context.Decimal("thresholdA");
        var limitB = context.Decimal("thresholdB");
        if (limitA <= 0 || limitA > limitB || limitB > 100)
        {
            throw Problem.Validation("thresholdB", "Use 0 < thresholdA ≤ thresholdB ≤ 100.");
        }
        context.Filter("Critério", criterion switch { "quantity" => "quantidade", "margin" => "margem", _ => "faturamento" });
        context.Filter("Loja", await context.NameOf("store", "storeId"));
        context.Filter("Categoria", await context.NameOf("product_category", "categoryId"));
        context.Filter("Classes", $"A até {Plain(limitA)}%, B até {Plain(limitB)}%");

        var categories = context.Uuid("categoryId") is { } category ? (await context.WithSubcategories(category)).ToArray() : null;
        var where = new Where().And("o.store_id = ?", context.Uuid("storeId")).And("p.category_id = any(?)", categories)
            .And("o.completed_at >= ?", context.Start).And("o.completed_at < ?", context.End);
        var sold = new Dictionary<Guid, Sold>();
        foreach (var each in await context.Rows("select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount),"
            + " sum(i.total - i.apportioned_discount - i.quantity * i.unit_cost) from sales_order o join sales_order_item i"
            + " on i.sales_order_id = o.id join product p on p.id = i.product_id where o.tenant_id = @tenant and o.status = 'completed'" + where
            + " group by p.id, p.sku, p.name", [.. where.Arguments]))
        {
            sold[(Guid)each[0]!] = new Sold((Guid)each[0]!, (string?)each[1], (string?)each[2], (decimal)each[3]!, (decimal)each[4]!,
                Round((decimal)each[5]!, 2));
        }
        if (context.Flag("includeZero"))
        {
            var products = new Where().And("p.category_id = any(?)", categories);
            foreach (var each in await context.Rows("select p.id, p.sku, p.name from product p where p.tenant_id = @tenant and p.active" + products, [.. products.Arguments]))
            {
                sold.TryAdd((Guid)each[0]!, new Sold((Guid)each[0]!, (string?)each[1], (string?)each[2], 0m, 0m, 0m));
            }
        }
        var list = sold.Values.OrderByDescending(s => s.By(criterion)).ThenByDescending(s => s.Quantity)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var total = list.Sum(s => s.By(criterion));
        var counts = new Dictionary<string, int> { ["A"] = 0, ["B"] = 0, ["C"] = 0 };
        var values = new Dictionary<string, decimal> { ["A"] = 0m, ["B"] = 0m, ["C"] = 0m };
        // The last product with a value takes the rounding (the ones without sale stay at zero)
        var last = list.Count - 1;
        while (last > 0 && list[last].By(criterion) == 0)
        {
            last--;
        }
        var cumulative = 0m;
        var rows = new List<Row>();
        for (var i = 0; i < list.Count; i++)
        {
            var each = list[i];
            var value = each.By(criterion);
            var percent = total == 0 || i > last ? 0.00m : i == last ? 100.00m - cumulative : Round(value * 100 / total, 2);
            cumulative += percent;
            var abc = value == 0 ? "C" : i == 0 || cumulative <= limitA ? "A" : cumulative <= limitB ? "B" : "C";
            counts[abc]++;
            values[abc] += value;
            var row = RowOf("rank", (long)i + 1, "sku", each.Sku, "name", each.Name, "quantity", each.Quantity, "revenue", each.Revenue,
                "percent", percent, "cumulative", cumulative, "abcClass", abc);
            if (cost)
            {
                row["margin"] = each.Margin;
            }
            rows.Add(row);
        }
        var notes = new List<string>();
        if (list.Count > 0)
        {
            foreach (var abc in counts.Keys)
            {
                var count = counts[abc];
                notes.Add($"Classe {abc}: {count}{(count == 1 ? " produto" : " produtos")} ({Share(count, list.Count)} dos itens, "
                    + $"{Share(values[abc], total)} do valor)");
            }
        }
        return new Data(cost ? Columns : Without("margin"), rows, notes);
    }

    private static string Share(decimal part, decimal whole) =>
        (whole == 0 ? 0.00m : Round(part * 100 / whole, 2)).ToString(System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',') + "%";

    private static string Plain(decimal value) => Stock.StockService.Plain(value);
}

/// <summary>
/// Sales (04 §12.2): the completed sales of the period aggregated by day, product,
/// category, seller, customer or payment method, with quantity, total, cost and margin.
/// Without sales.view_all, only the user's own sales.
/// </summary>
public sealed class SalesReport() : Report("sales", "Vendas", "Vendas concluídas agregadas por dia, produto, vendedor e outros", "vendas",
    "reports.sales", true,
    [
        Of("label", "Descrição"), Summed("count", "Vendas", Integer), Of("quantity", "Quantidade", Quantity), MoneyOf("total", "Total"),
        MoneyOf("cost", "Custo"), MoneyOf("margin", "Margem"), Of("marginPercent", "Margem %", Percent),
    ],
    Param.Need("dateFrom", "De", PDate), Param.Need("dateTo", "Até", PDate),
    Param.Choice("groupBy", "Agrupar por", "day", "day", "product", "category", "seller", "customer", "payment_method"),
    Param.Of("storeId", "Loja", PUuid))
{
    private sealed class Line(string label, DateOnly? day)
    {
        public string Label => label;
        public DateOnly? Day => day;
        public long Count;
        public decimal? Quantity;
        public decimal Total;
        public decimal? Cost;
    }

    public override async Task<Data> Query(Context context)
    {
        var groupBy = context.String("groupBy")!;
        context.Filter("Agrupamento", groupBy switch
        {
            "product" => "produto",
            "category" => "categoria",
            "seller" => "vendedor",
            "customer" => "cliente",
            "payment_method" => "forma de pagamento",
            _ => "dia",
        });
        context.Filter("Loja", await context.NameOf("store", "storeId"));
        var cost = await context.Can("products.view_cost") && groupBy != "payment_method";
        var where = await Reports.CompletedSales(context);
        var lines = new Dictionary<object, Line>();
        switch (groupBy)
        {
            case "product" or "category":
                var key = groupBy == "product" ? "p.id, p.sku || ' — ' || p.name" : "c.id, coalesce(c.name, 'Sem categoria')";
                foreach (var each in await context.Rows($"select {key}, count(distinct o.id), sum(i.quantity), sum(i.total - i.apportioned_discount),"
                    + " sum(i.quantity * i.unit_cost) from sales_order o join sales_order_item i on i.sales_order_id = o.id"
                    + " join product p on p.id = i.product_id left join product_category c on c.id = p.category_id"
                    + $" where o.status = 'completed'{where} group by {key}", [.. where.Arguments]))
                {
                    lines[each[0] ?? "none"] = new Line((string)each[1]!, null)
                    {
                        Count = (long)each[2]!,
                        Quantity = (decimal)each[3]!,
                        Total = (decimal)each[4]!,
                        Cost = Round((decimal)each[5]!, 2),
                    };
                }
                break;
            case "payment_method":
                foreach (var each in await context.Rows("select m.id, m.name, count(distinct o.id), sum(pay.amount) from sales_order o"
                    + " join sales_order_payment pay on pay.sales_order_id = o.id join payment_method m on m.id = pay.payment_method_id"
                    + $" where o.status = 'completed'{where} group by m.id, m.name", [.. where.Arguments]))
                {
                    lines[each[0]!] = new Line((string)each[1]!, null) { Count = (long)each[2]!, Total = (decimal)each[3]! };
                }
                break;
            default:
                foreach (var each in await context.Rows("select o.completed_at, o.seller_id, o.customer_name, o.total, o.total_cost"
                    + $" from sales_order o where o.status = 'completed'{where}", [.. where.Arguments]))
                {
                    var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime((DateTimeOffset)each[0]!, Clock.Zone).DateTime);
                    object id = groupBy switch
                    {
                        "seller" => each[1] ?? "none",
                        "customer" => each[2] ?? "none",
                        _ => day,
                    };
                    if (!lines.TryGetValue(id, out var line))
                    {
                        line = new Line(groupBy switch
                        {
                            "seller" => each[1] is null ? "Sem vendedor" : (await context.UserName((Guid)each[1]!))!,
                            "customer" => (string?)each[2] ?? "Consumidor final",
                            _ => ReportCsv.Day(day),
                        }, day);
                        lines[id] = line;
                    }
                    line.Count++;
                    line.Total += (decimal)each[3]!;
                    line.Cost = (line.Cost ?? 0m) + (each[4] as decimal? ?? 0m);
                }
                break;
        }
        var sorted = groupBy == "day" ? lines.Values.OrderBy(l => l.Day).ToList() : lines.Values.OrderByDescending(l => l.Total).ToList();
        var rows = new List<Row>();
        foreach (var line in sorted)
        {
            var row = RowOf("label", line.Label, "count", line.Count, "quantity", line.Quantity, "total", line.Total);
            if (cost && line.Cost is { } spent)
            {
                var margin = line.Total - spent;
                row["cost"] = spent;
                row["margin"] = margin;
                row["marginPercent"] = line.Total == 0 ? null : Round(margin * 100 / line.Total, 2);
            }
            rows.Add(row);
        }
        var columns = cost ? [.. Columns] : Without("cost", "margin", "marginPercent");
        columns[0] = Of("label", groupBy switch
        {
            "product" => "Produto",
            "category" => "Categoria",
            "seller" => "Vendedor",
            "customer" => "Cliente",
            "payment_method" => "Forma de pagamento",
            _ => "Dia",
        });
        return new Data(columns, rows);
    }
}

/// <summary>
/// Detailed sales (04 §12.2): each sale issued in the period with its customer, seller,
/// payment methods, discount and total. Without sales.view_all, only the user's own sales.
/// </summary>
public sealed class SalesOrdersReport() : Report("sales-orders", "Vendas detalhadas", "Cada venda com cliente, vendedor e pagamentos",
    "vendas-detalhadas", "reports.sales", true,
    [
        Of("code", "Número"), Of("issueDate", "Data", Date), Of("customer", "Cliente"), Of("seller", "Vendedor"), Of("status", "Situação"),
        Of("methods", "Pagamento"), MoneyOf("discount", "Desconto"), MoneyOf("total", "Total"),
    ],
    Param.Need("dateFrom", "De", PDate), Param.Need("dateTo", "Até", PDate), Param.Enum("status", "Situação", false, "salesOrderStatus"),
    Param.Of("sellerId", "Vendedor", PUuid), Param.Of("customerId", "Cliente", PUuid), Param.Of("storeId", "Loja", PUuid))
{
    public override async Task<Data> Query(Context context)
    {
        context.Filter("Situação", Enums.Label("salesOrderStatus", context.String("status")));
        context.Filter("Vendedor", await context.UserName(context.Uuid("sellerId")));
        context.Filter("Cliente", await context.NameOf("partner", "customerId"));
        context.Filter("Loja", await context.NameOf("store", "storeId"));
        var seller = await context.Can(Reports.SalesViewAll) ? context.Uuid("sellerId") : context.UserId;
        var where = new Where().And("o.issue_date >= ?", context.Date("dateFrom")).And("o.issue_date <= ?", context.Date("dateTo"))
            .And("o.status = ?", context.String("status")).And("o.seller_id = ?", seller).And("o.customer_id = ?", context.Uuid("customerId"))
            .And("o.store_id = ?", context.Uuid("storeId"));
        var orders = await context.Rows("select o.id, o.code, o.issue_date, o.customer_name, o.seller_id, o.status, o.discount_amount, o.total"
            + " from sales_order o where o.tenant_id = @tenant" + where + " order by o.issue_date, o.number", [.. where.Arguments]);
        var methods = new Dictionary<Guid, List<string>>();
        if (orders.Count > 0)
        {
            foreach (var row in await context.Rows("select p.sales_order_id, m.name from sales_order_payment p join payment_method m"
                + " on m.id = p.payment_method_id where p.tenant_id = @tenant and p.sales_order_id = any(@p0) order by m.sort_order", orders.Select(o => (Guid)o[0]!).ToArray()))
            {
                var list = methods.TryGetValue((Guid)row[0]!, out var found) ? found : methods[(Guid)row[0]!] = [];
                if (!list.Contains((string)row[1]!))
                {
                    list.Add((string)row[1]!);
                }
            }
        }
        var rows = new List<Row>();
        foreach (var order in orders)
        {
            rows.Add(RowOf("code", order[1], "issueDate", order[2], "customer", order[3] ?? "Consumidor final", "seller",
                await context.UserName(order[4] as Guid?), "status", Enums.Label("salesOrderStatus", (string?)order[5]), "methods",
                string.Join(", ", methods.GetValueOrDefault((Guid)order[0]!, [])), "discount", order[6], "total", order[7]));
        }
        return new Data(Columns, rows);
    }
}

/// <summary>
/// Commissions (04 §12.2): of the sellers, over the net items of their completed sales
/// (the item's percentage, or the member's when the item has none); of the technicians,
/// over the service items of the orders delivered, with the member's percentage. Without
/// sales.view_all, only the user's own.
/// </summary>
public sealed class CommissionsReport() : Report("commissions", "Comissões", "Comissões de vendedores e técnicos no período", "comissoes",
    "reports.sales", false,
    [
        Of("person", "Nome"), Of("role", "Função"), Summed("documents", "Documentos", Integer), MoneyOf("base", "Base"),
        Of("percent", "% médio", Percent), MoneyOf("commission", "Comissão"),
    ],
    Param.Need("dateFrom", "De", PDate), Param.Need("dateTo", "Até", PDate), Param.Of("userId", "Vendedor ou técnico", PUuid))
{
    private sealed class Line(string person, string role)
    {
        public string Person => person;
        public string Role => role;
        public HashSet<Guid> Documents { get; } = [];
        public decimal Base;
        public decimal Commission;
    }

    public override async Task<Data> Query(Context context)
    {
        var person = await context.Can(Reports.SalesViewAll) ? context.Uuid("userId") : context.UserId;
        context.Filter("Pessoa", await context.UserName(context.Uuid("userId")));
        var percents = (await context.Rows("select user_id, commission_percent from membership where tenant_id = @tenant"))
            .ToDictionary(r => (Guid)r[0]!, r => (decimal)r[1]!);
        var lines = new Dictionary<string, Line>();
        var sales = new Where().And("o.completed_at >= ?", context.Start).And("o.completed_at < ?", context.End).And("o.seller_id = ?", person);
        foreach (var each in await context.Rows("select o.seller_id, o.id, i.total - i.apportioned_discount, i.commission_percent"
            + " from sales_order o join sales_order_item i on i.sales_order_id = o.id where o.tenant_id = @tenant and o.status = 'completed'"
            + " and o.seller_id is not null" + sales, [.. sales.Arguments]))
        {
            var seller = (Guid)each[0]!;
            var percent = each[3] is decimal own && own > 0 ? own : percents.GetValueOrDefault(seller);
            Add(await LineOf(context, lines, "seller", seller, "Vendedor"), (Guid)each[1]!, (decimal)each[2]!, percent);
        }
        var services = new Where().And("o.delivered_at >= ?", context.Start).And("o.delivered_at < ?", context.End)
            .And("coalesce(i.technician_id, o.technician_id) = ?", person);
        foreach (var each in await context.Rows("select coalesce(i.technician_id, o.technician_id), o.id, i.total from service_order o"
            + " join service_order_item i on i.service_order_id = o.id where o.tenant_id = @tenant and o.status = 'delivered' and i.kind = 'service'"
            + " and coalesce(i.technician_id, o.technician_id) is not null" + services, [.. services.Arguments]))
        {
            var technician = (Guid)each[0]!;
            Add(await LineOf(context, lines, "technician", technician, "Técnico"), (Guid)each[1]!, (decimal)each[2]!,
                percents.GetValueOrDefault(technician));
        }
        var rows = lines.Values.OrderBy(l => l.Person, StringComparer.Ordinal).ThenBy(l => l.Role, StringComparer.Ordinal).Select(line =>
        {
            var commission = Round(line.Commission, 2);
            return RowOf("person", line.Person, "role", line.Role, "documents", (long)line.Documents.Count, "base", line.Base,
                "percent", line.Base == 0 ? null : Round(commission * 100 / line.Base, 2), "commission", commission);
        }).ToList();
        return new Data(Columns, rows);
    }

    private static async Task<Line> LineOf(Context context, Dictionary<string, Line> lines, string kind, Guid user, string role)
    {
        var key = kind + "/" + user;
        if (!lines.TryGetValue(key, out var line))
        {
            line = lines[key] = new Line((await context.UserName(user))!, role);
        }
        return line;
    }

    private static void Add(Line line, Guid document, decimal amount, decimal percent)
    {
        line.Documents.Add(document);
        line.Base += amount;
        line.Commission += Round(amount * percent / 100, 6);
    }
}

/// <summary>
/// Service orders (04 §12.2): the orders opened in the period by status, with their totals;
/// the mean time from opening to completion and the revenue of the delivered ones. Without
/// service_orders.view_all, only the technician's own orders.
/// </summary>
public sealed class ServiceOrdersReport() : Report("service-orders", "Ordens de serviço", "OS por situação, tempo médio e faturamento",
    "ordens-de-servico", "reports.sales", false,
    [Of("status", "Situação"), Summed("count", "Quantidade", Integer), MoneyOf("total", "Valor")],
    Param.Need("dateFrom", "De", PDate), Param.Need("dateTo", "Até", PDate), Param.Of("technicianId", "Técnico", PUuid))
{
    public override async Task<Data> Query(Context context)
    {
        context.Filter("Técnico", await context.UserName(context.Uuid("technicianId")));
        var technician = await context.Can("service_orders.view_all") ? context.Uuid("technicianId") : context.UserId;
        var where = new Where().And("o.opened_at >= ?", context.Start).And("o.opened_at < ?", context.End).And("o.technician_id = ?", technician);
        var byStatus = Enums.All["serviceOrderStatus"].ToDictionary(o => o.Value, _ => (Count: 0L, Total: 0m));
        var time = TimeSpan.Zero;
        long timed = 0;
        var revenue = 0m;
        long delivered = 0;
        foreach (var each in await context.Rows("select o.status, o.total, o.opened_at, o.completed_at from service_order o where o.tenant_id = @tenant" + where,
            [.. where.Arguments]))
        {
            var status = (string)each[0]!;
            var total = (decimal)each[1]!;
            var line = byStatus[status];
            byStatus[status] = (line.Count + 1, line.Total + total);
            if (each[3] is DateTimeOffset completed)
            {
                time += completed - (DateTimeOffset)each[2]!;
                timed++;
            }
            if (status == "delivered")
            {
                revenue += total;
                delivered++;
            }
        }
        var rows = byStatus.Where(s => s.Value.Count > 0)
            .Select(s => RowOf("status", Enums.Label("serviceOrderStatus", s.Key), "count", s.Value.Count, "total", s.Value.Total)).ToList();
        var notes = new List<string>();
        if (timed > 0)
        {
            notes.Add($"Tempo médio de atendimento (abertura à conclusão): {Duration(time / timed)} em {timed}"
                + (timed == 1 ? " OS concluída" : " OS concluídas"));
        }
        notes.Add($"Faturamento das entregues: {ReportCsv.Money(revenue)} em {delivered} OS");
        return new Data(Columns, rows, notes);
    }

    private static string Duration(TimeSpan duration)
    {
        var hours = (long)duration.TotalHours;
        return hours >= 24 ? $"{hours / 24} d {hours % 24} h" : $"{hours} h {duration.Minutes} min";
    }
}

/// <summary>
/// Payables or receivables (04 §12.2): the installments due in the period with partner,
/// document, amount, paid and balance, grouped by status with their subtotals. The
/// cancelled ones only when asked for.
/// </summary>
public sealed class FinancialTitlesReport() : Report("financial-titles", "Contas a pagar e receber",
    "Parcelas por vencimento, com totais por situação", "contas", "reports.financial", true,
    [
        Of("dueDate", "Vencimento", Date), Of("partner", "Parceiro"), Of("code", "Título"), Of("document", "Documento"),
        Of("description", "Descrição"), MoneyOf("amount", "Valor"), MoneyOf("paid", "Pago"), MoneyOf("remaining", "Saldo"),
    ],
    new Param("kind", "Tipo", PEnum, true, null, ["receivable", "payable"]), Param.Need("dateFrom", "De", PDate),
    Param.Need("dateTo", "Até", PDate), new Param("status", "Situação", PEnum, false, null, ["open", "partial", "paid", "cancelled"]),
    Param.Of("partnerId", "Parceiro", PUuid))
{
    public override bool Grouped => true;

    public override string GroupLabel => "Situação";

    public override async Task<Data> Query(Context context)
    {
        var kind = context.String("kind");
        context.Filter("Tipo", Enums.Label("financialTitleKind", kind));
        context.Filter("Situação", Enums.Label("financialInstallmentStatus", context.String("status")));
        context.Filter("Parceiro", await context.NameOf("partner", "partnerId"));
        var status = context.String("status");
        var where = new Where().And("t.kind = ?", kind).And("i.due_date >= ?", context.Date("dateFrom")).And("i.due_date <= ?", context.Date("dateTo"))
            .And("i.status = ?", status).And(status is null, "i.status <> 'cancelled'").And("t.partner_id = ?", context.Uuid("partnerId"));
        var rows = new List<Row>();
        foreach (var each in await context.Rows("select i.status, i.due_date, p.name, t.code, i.installment_number, i.installments_count,"
            + " t.document_number, t.description, i.amount, i.paid_amount from financial_title t join financial_installment i on i.title_id = t.id"
            + " left join partner p on p.id = t.partner_id where t.tenant_id = @tenant" + where + " order by case i.status when 'open' then 0"
            + " when 'partial' then 1 when 'paid' then 2 else 3 end, i.due_date, t.number, i.installment_number", [.. where.Arguments]))
        {
            var amount = (decimal)each[8]!;
            var paid = (decimal)each[9]!;
            rows.Add(RowOf("group", Enums.Label("financialInstallmentStatus", (string?)each[0]), "dueDate", each[1], "partner", each[2],
                "code", $"{each[3]} {each[4]}/{each[5]}", "document", each[6], "description", each[7], "amount", amount, "paid", paid,
                "remaining", (string?)each[0] == "cancelled" ? 0.00m : amount - paid));
        }
        return new Data(Columns, rows);
    }
}

/// <summary>
/// Cash flow (04 §12.2): money in and out by day and the accumulated balance from the
/// balance before the period. realized takes the transactions; projected adds, from
/// today on, the balances of the open installments by their due dates. Without an
/// account, the transfers between accounts are left out (they cancel each other).
/// </summary>
public sealed class CashFlowReport() : Report("cash-flow", "Fluxo de caixa", "Entradas, saídas e saldo por dia", "fluxo-de-caixa",
    "reports.financial", false,
    [Of("date", "Data", Date), MoneyOf("inflow", "Entradas"), MoneyOf("outflow", "Saídas"), MoneyOf("net", "Resultado"), Of("balance", "Saldo", Money)],
    Param.Need("dateFrom", "De", PDate), Param.Need("dateTo", "Até", PDate), Param.Of("accountId", "Conta", PUuid),
    Param.Choice("mode", "Modo", "realized", "realized", "projected"))
{
    public override async Task<Data> Query(Context context)
    {
        var account = context.Uuid("accountId");
        var projected = context.String("mode") == "projected";
        context.Filter("Conta", await context.NameOf("financial_account", "accountId"));
        context.Filter("Modo", projected ? "projetado" : "realizado");
        var from = context.Date("dateFrom")!.Value;
        var to = context.Date("dateTo")!.Value;
        var accounts = new Where().And("a.id = ?", account);
        var opening = (decimal)(await context.Scalar("select coalesce(sum(a.opening_balance), 0) from financial_account a where a.tenant_id = @tenant" + accounts,
            [.. accounts.Arguments]))!;
        var before = Transactions(account).And("t.transaction_date < ?", from);
        opening += (decimal)(await context.Scalar("select coalesce(sum(case when t.direction = 'credit' then t.amount else -t.amount end), 0)"
            + " from financial_transaction t where t.tenant_id = @tenant" + before, [.. before.Arguments]))!;
        var days = new SortedDictionary<DateOnly, (decimal In, decimal Out)>();
        void Add(DateOnly day, decimal input, decimal output)
        {
            var current = days.GetValueOrDefault(day, (In: 0.00m, Out: 0.00m));
            days[day] = (current.In + input, current.Out + output);
        }
        var period = Transactions(account).And("t.transaction_date >= ?", from).And("t.transaction_date <= ?", to);
        foreach (var each in await context.Rows("select t.transaction_date, sum(case when t.direction = 'credit' then t.amount else 0 end),"
            + " sum(case when t.direction = 'debit' then t.amount else 0 end) from financial_transaction t where t.tenant_id = @tenant" + period
            + " group by t.transaction_date", [.. period.Arguments]))
        {
            Add((DateOnly)each[0]!, (decimal)each[1]!, (decimal)each[2]!);
        }
        var today = Clock.Today();
        if (projected && to >= today)
        {
            var start = from > today ? from : today;
            foreach (var each in await context.Rows("select i.due_date, t.kind, sum(i.amount - i.paid_amount) from financial_title t"
                + " join financial_installment i on i.title_id = t.id where t.tenant_id = @tenant and i.status in ('open', 'partial') and i.due_date >= @p0"
                + " and i.due_date <= @p1 group by i.due_date, t.kind", start, to))
            {
                var amount = (decimal)each[2]!;
                var input = (string)each[1]! == "receivable";
                Add((DateOnly)each[0]!, input ? amount : 0m, input ? 0m : amount);
            }
            context.Filter("Previsto", "parcelas em aberto a partir de " + ReportCsv.Day(start));
        }
        var rows = new List<Row>();
        var balance = opening;
        foreach (var (day, (input, output)) in days)
        {
            var net = input - output;
            balance += net;
            rows.Add(RowOf("date", day, "inflow", input, "outflow", output, "net", net, "balance", balance));
        }
        return new Data(Columns, rows, ["Saldo inicial: " + ReportCsv.Money(opening), "Saldo final: " + ReportCsv.Money(balance)]);
    }

    private static Where Transactions(Guid? account) => new Where().And("t.account_id = ?", account).And(account is null, "t.kind <> 'transfer'");
}

/// <summary>
/// Simplified income statement (04 §12.2), by competence: the titles not cancelled whose
/// competence (or issue) date is in the period, plus the transactions with a category that
/// do not settle a title (manual ones, card fees), each by its category's dre_group.
/// Expenses come negative; the percentages are over the gross revenue.
/// </summary>
public sealed class DreReport() : Report("dre", "DRE simplificado", "Demonstração do resultado por competência", "dre", "reports.financial", false,
    [Of("line", "Conta"), Of("amount", "Valor", Money), Of("percent", "% da receita", Percent)],
    Param.Of("month", "Mês", PMonth), Param.Of("dateFrom", "De", PDate), Param.Of("dateTo", "Até", PDate))
{
    // The groups in the order of the statement, with their label
    private static readonly (string Group, string Label)[] Groups =
    [
        ("gross_revenue", "Receita bruta"), ("deductions", "(−) Deduções"), ("cogs", "(−) Custo das mercadorias"),
        ("operating_expenses", "(−) Despesas operacionais"), ("financial_income", "(+) Receitas financeiras"),
        ("financial_expenses", "(−) Despesas financeiras"), ("other", "(±) Outras receitas e despesas"),
    ];

    public override async Task<Data> Query(Context context)
    {
        var month = context.Month("month");
        var from = month ?? context.Date("dateFrom");
        var to = month?.AddMonths(1).AddDays(-1) ?? context.Date("dateTo");
        if (from is null || to is null)
        {
            throw Problem.Validation("month", "Informe o mês ou o período (dateFrom e dateTo).");
        }
        if (month is { } m)
        {
            context.Filter("Mês", $"{m.Month:00}/{m.Year}");
        }
        var known = Groups.Select(g => g.Group).ToHashSet();
        var categories = (await context.Rows("select id, code, name, kind, dre_group from financial_category where tenant_id = @tenant and parent_id is not null order by code"))
            .Select(r => (Id: (Guid)r[0]!, Code: (string)r[1]!, Name: (string)r[2]!, Kind: (string)r[3]!,
                Group: r[4] is string g && known.Contains(g) ? g : "other")).ToList();
        // The amount of each category, positive in its own sense (income in, expense out)
        var amounts = new Dictionary<Guid, decimal>();
        foreach (var each in await context.Rows("select category_id, sum(total_amount) from financial_title where tenant_id = @tenant and status <> 'cancelled'"
            + " and coalesce(competence_date, issue_date) between @p0 and @p1 group by category_id", from, to))
        {
            amounts[(Guid)each[0]!] = amounts.GetValueOrDefault((Guid)each[0]!) + (decimal)each[1]!;
        }
        foreach (var each in await context.Rows("select t.category_id, c.kind, sum(case when t.direction = 'credit' then t.amount else -t.amount end)"
            + " from financial_transaction t join financial_category c on c.id = t.category_id where t.tenant_id = @tenant and t.kind <> 'settlement'"
            + " and not exists (select 1 from financial_transaction r where r.id = t.reversal_of and r.kind = 'settlement')"
            + " and t.transaction_date between @p0 and @p1 group by t.category_id, c.kind", from, to))
        {
            var signed = (decimal)each[2]!;
            amounts[(Guid)each[0]!] = amounts.GetValueOrDefault((Guid)each[0]!) + ((string)each[1]! == "income" ? signed : -signed);
        }
        var totals = Groups.ToDictionary(g => g.Group, _ => 0.00m);
        var lines = Groups.ToDictionary(g => g.Group, _ => new List<Row>());
        foreach (var category in categories)
        {
            if (!amounts.TryGetValue(category.Id, out var amount) || amount == 0)
            {
                continue;
            }
            var value = category.Kind == "income" ? amount : -amount;
            totals[category.Group] += value;
            lines[category.Group].Add(RowOf("line", $"    {category.Code} {category.Name}", "amount", value));
        }
        var gross = totals["gross_revenue"];
        var rows = new List<Row>();
        var result = 0.00m;
        foreach (var (group, label) in Groups)
        {
            rows.Add(Line(label, totals[group], gross));
            foreach (var each in lines[group])
            {
                each["percent"] = PercentOf((decimal)each["amount"]!, gross);
                rows.Add(each);
            }
            result += totals[group];
            switch (group)
            {
                case "deductions":
                    rows.Add(Line("= Receita líquida", result, gross));
                    break;
                case "cogs":
                    rows.Add(Line("= Lucro bruto", result, gross));
                    break;
                case "operating_expenses":
                    rows.Add(Line("= Resultado operacional", result, gross));
                    break;
            }
        }
        rows.Add(Line("= Resultado líquido", result, gross));
        return new Data(Columns, rows);
    }

    private static Row Line(string label, decimal amount, decimal gross) => RowOf("line", label, "amount", amount, "percent", PercentOf(amount, gross));

    private static decimal? PercentOf(decimal amount, decimal gross) => gross == 0 ? null : Round(amount * 100 / gross, 2);
}

/// <summary>
/// Overdue by range (04 §12.2): by partner, the balance of the installments past due today
/// in the ranges 1–30, 31–60, 61–90 and over 90 days.
/// </summary>
public sealed class AgingReport() : Report("aging", "Vencidos por faixa", "Saldo vencido por parceiro, por dias de atraso", "vencidos-por-faixa",
    "reports.financial", false,
    [
        Of("partner", "Parceiro"), MoneyOf("days30", "1–30 dias"), MoneyOf("days60", "31–60 dias"), MoneyOf("days90", "61–90 dias"),
        MoneyOf("over90", "Mais de 90"), MoneyOf("total", "Total"),
    ],
    new Param("kind", "Tipo", PEnum, true, null, ["receivable", "payable"]))
{
    private static readonly string[] Ranges = ["days30", "days60", "days90", "over90"];

    public override async Task<Data> Query(Context context)
    {
        var kind = context.String("kind");
        var today = Clock.Today();
        context.Filter("Tipo", Enums.Label("financialTitleKind", kind));
        context.Filter("Posição em", ReportCsv.Day(today));
        var partners = new Dictionary<string, Row>();
        foreach (var each in await context.Rows("select coalesce(p.name, 'Sem parceiro'), i.due_date, i.amount - i.paid_amount from financial_title t"
            + " join financial_installment i on i.title_id = t.id left join partner p on p.id = t.partner_id where t.tenant_id = @tenant and t.kind = @p0"
            + " and i.status in ('open', 'partial') and i.due_date < @p1", kind, today))
        {
            var days = today.DayNumber - ((DateOnly)each[1]!).DayNumber;
            var range = days <= 30 ? "days30" : days <= 60 ? "days60" : days <= 90 ? "days90" : "over90";
            var remaining = (decimal)each[2]!;
            var name = (string)each[0]!;
            if (!partners.TryGetValue(name, out var row))
            {
                row = RowOf("partner", name, "total", 0.00m);
                foreach (var key in Ranges)
                {
                    row[key] = 0.00m;
                }
                partners[name] = row;
            }
            row[range] = (decimal)row[range]! + remaining;
            row["total"] = (decimal)row["total"]! + remaining;
        }
        return new Data(Columns, partners.Values.OrderByDescending(r => (decimal)r["total"]!).ToList());
    }
}

/// <summary>
/// Cash closing (04 §12.2): the sales of a session by payment method, and the opening,
/// withdrawals, supplies, expected, declared and difference. The operator of the session,
/// or whoever has cash_sessions.read_all.
/// </summary>
public sealed class CashSessionReport() : Report("cash-session", "Fechamento de caixa", "Vendas por forma de pagamento e conferência do dinheiro",
    "fechamento-de-caixa", null, false, [Of("method", "Forma de pagamento"), MoneyOf("amount", "Valor")],
    Param.Need("sessionId", "Sessão de caixa", PUuid))
{
    public const string ReadAll = "cash_sessions.read_all";

    public override async Task<bool> Allowed(Current current) => await current.Can(ReadAll) || await current.Can("cash_sessions.open");

    public override async Task<Data> Query(Context context)
    {
        var id = context.Uuid("sessionId");
        var session = await context.Db.Set<CashSession>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id);
        if (session is null || !await context.Can(ReadAll) && session.OperatorId != context.UserId)
        {
            throw Problem.NotFound();
        }
        var summary = await CashSessionEndpoints.SummaryOf(context.Db, session);
        context.Filter("Operador", await context.UserName(session.OperatorId));
        context.Filter("Aberto em", ReportCsv.Text(session.OpenedAt));
        context.Filter("Fechado em", session.ClosedAt is null ? "em aberto" : ReportCsv.Text(session.ClosedAt));
        var rows = summary.Methods.Select(m => RowOf("method", m.Name, "amount", m.Amount)).ToList();
        var notes = new List<string>
        {
            "Abertura: " + ReportCsv.Money(summary.OpeningAmount),
            "Vendas em dinheiro: " + ReportCsv.Money(summary.CashSales),
            "Suprimentos: " + ReportCsv.Money(summary.Supplies),
            "Sangrias: " + ReportCsv.Money(summary.Withdrawals),
            "Esperado em dinheiro: " + ReportCsv.Money(summary.Expected),
        };
        if (session.ClosingAmountDeclared is { } declared)
        {
            notes.Add("Declarado: " + ReportCsv.Money(declared));
            notes.Add("Diferença: " + ReportCsv.Money(session.Difference ?? 0m));
        }
        return new Data(Columns, rows, notes);
    }
}
