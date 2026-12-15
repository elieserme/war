using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Enums;
using static Decisao.Api.Features.Reports.ReportCatalog;

namespace Decisao.Api.Features.Reports;

/// <summary>The reports of sales, commissions and service orders</summary>
public static class SalesReports
{
    private sealed record Sold(object? Sku, object? Name, decimal Quantity, decimal Revenue, decimal Margin)
    {
        public decimal By(string criterion) => criterion switch
        {
            "quantity" => Quantity,
            "margin" => Margin,
            _ => Revenue,
        };
    }

    /// <summary>
    /// The ABC curve (04 §12.3): the products of the completed sales of the period by the
    /// criterion, each with its share and the accumulated one, classified A up to thresholdA,
    /// B up to thresholdB and C after. The last product takes the rounding so the accumulated
    /// closes at 100,00%
    /// </summary>
    public static async Task<ReportData> AbcCurve(ReportContext c)
    {
        var criterion = c.StringOr("criterion", "revenue");
        var cost = c.Can(ViewCost);
        if (criterion == "margin" && !cost)
        {
            throw Problem.Forbidden("forbidden", "Permissão necessária: products.view_cost").ToException();
        }
        decimal limitA = c.Decimal("thresholdA"), limitB = c.Decimal("thresholdB");
        if (limitA <= 0 || limitA > limitB || limitB > 100)
        {
            throw Problem.Invalid("thresholdB", "Use 0 < thresholdA ≤ thresholdB ≤ 100.").ToException();
        }
        c.Filter("Critério", criterion switch { "quantity" => "quantidade", "margin" => "margem", _ => "faturamento" });
        c.Filter("Loja", await c.NameOf("store", "storeId"));
        c.Filter("Categoria", await c.NameOf("product_category", "categoryId"));
        c.Filter("Classes", $"A até {Plain(limitA)}%, B até {Plain(limitB)}%");
        var categories = await c.Categories();
        var sql = c.Sql("""
            select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount),
            sum(i.total - i.apportioned_discount - i.quantity * i.unit_cost) from sales_order o
            join sales_order_item i on i.sales_order_id = o.id join product p on p.id = i.product_id
            where o.tenant_id = $1 and o.status = 'completed'
            """);
        sql.And("o.store_id = ?", c.Uuid("storeId")).And("p.category_id = any(?)", categories)
            .And("o.completed_at >= ?", c.Start).And("o.completed_at < ?", c.End).Push(" group by p.id, p.sku, p.name");
        var products = new List<Sold>();
        var seen = new HashSet<string>();
        foreach (var each in await c.Rows(sql))
        {
            seen.Add(Cells.Text(each[0]));
            products.Add(new Sold(each[1], each[2], Cells.Dec(each[3]), Cells.Dec(each[4]), Cells.Fix(Cells.Dec(each[5]), 2)));
        }
        if (c.Flag("includeZero"))
        {
            var others = c.Sql("select p.id, p.sku, p.name from product p where p.tenant_id = $1 and p.active")
                .And("p.category_id = any(?)", categories);
            foreach (var each in await c.Rows(others))
            {
                if (seen.Add(Cells.Text(each[0])))
                {
                    products.Add(new Sold(each[1], each[2], 0m, 0m, 0m));
                }
            }
        }
        products = products.OrderByDescending(s => s.By(criterion)).ThenByDescending(s => s.Quantity)
            .ThenBy(s => Cells.Text(s.Name).ToLowerInvariant(), StringComparer.Ordinal).ToList();
        var total = products.Sum(s => s.By(criterion));
        var counts = new Dictionary<string, long> { ["A"] = 0, ["B"] = 0, ["C"] = 0 };
        var values = new Dictionary<string, decimal> { ["A"] = 0, ["B"] = 0, ["C"] = 0 };
        // The last product with a value takes the rounding (the ones without sale stay at zero)
        var last = Math.Max(products.Count - 1, 0);
        while (last > 0 && products[last].By(criterion) == 0)
        {
            last--;
        }
        var cumulative = 0m;
        var rows = new List<ReportRow>();
        for (var i = 0; i < products.Count; i++)
        {
            var each = products[i];
            var value = each.By(criterion);
            var percent = total == 0 || i > last ? 0.00m : i == last ? 100.00m - cumulative : Cells.PercentOf(value, total);
            cumulative += percent;
            var abc = value == 0 ? "C" : i == 0 || cumulative <= limitA ? "A" : cumulative <= limitB ? "B" : "C";
            counts[abc]++;
            values[abc] += value;
            var row = ReportRow.Of("rank", (long)(i + 1), "sku", each.Sku, "name", each.Name, "quantity", each.Quantity,
                "revenue", each.Revenue, "percent", percent, "cumulative", cumulative, "abcClass", abc);
            if (cost)
            {
                row["margin"] = each.Margin;
            }
            rows.Add(row);
        }
        var notes = new List<string>();
        if (products.Count > 0)
        {
            foreach (var abc in new[] { "A", "B", "C" })
            {
                var noun = counts[abc] == 1 ? "produto" : "produtos";
                notes.Add($"Classe {abc}: {counts[abc]} {noun} ({Share(counts[abc], products.Count)} dos itens, {Share(values[abc], total)} do valor)");
            }
        }
        return new ReportData(cost ? c.Columns : Without(c.Columns, "margin"), rows, notes);
    }

    private static string Plain(decimal value) => Common.Json.JsonConventions.Plain(value);

    private sealed class Line(string label)
    {
        public string Label { get; } = label;
        public DateOnly Day { get; init; }
        public long Count { get; set; }
        public decimal? Quantity { get; init; }
        public decimal Total { get; set; }
        public decimal? Cost { get; set; }
    }

    /// <summary>
    /// The completed sales of the period aggregated by day, product, category, seller,
    /// customer or payment method, with quantity, total, cost and margin. Without
    /// sales.view_all, only the user's own sales
    /// </summary>
    public static async Task<ReportData> Sales(ReportContext c)
    {
        var groupBy = c.StringOr("groupBy", "day");
        var (name, title) = groupBy switch
        {
            "product" => ("produto", "Produto"),
            "category" => ("categoria", "Categoria"),
            "seller" => ("vendedor", "Vendedor"),
            "customer" => ("cliente", "Cliente"),
            "payment_method" => ("forma de pagamento", "Forma de pagamento"),
            _ => ("dia", "Dia"),
        };
        c.Filter("Agrupamento", name);
        c.Filter("Loja", await c.NameOf("store", "storeId"));
        var cost = c.Can(ViewCost) && groupBy != "payment_method";
        var lines = new List<Line>();
        switch (groupBy)
        {
            case "product" or "category":
            {
                var key = groupBy == "product" ? "p.id, p.sku || ' — ' || p.name" : "c.id, coalesce(c.name, 'Sem categoria')";
                var sql = c.Sql($"""
                    select {key}, count(distinct o.id), sum(i.quantity), sum(i.total - i.apportioned_discount),
                    sum(i.quantity * i.unit_cost) from sales_order o join sales_order_item i on i.sales_order_id = o.id
                    join product p on p.id = i.product_id left join product_category c on c.id = p.category_id
                    where o.tenant_id = $1 and o.status = 'completed'
                    """).CompletedSales(c).Push(" group by " + key);
                foreach (var each in await c.Rows(sql))
                {
                    lines.Add(new Line(Cells.Text(each[1]))
                    {
                        Count = Cells.Long(each[2]), Quantity = Cells.Dec(each[3]), Total = Cells.Dec(each[4]),
                        Cost = Cells.Fix(Cells.Dec(each[5]), 2),
                    });
                }
                break;
            }
            case "payment_method":
            {
                var sql = c.Sql("""
                    select m.id, m.name, count(distinct o.id), sum(pay.amount) from sales_order o
                    join sales_order_payment pay on pay.sales_order_id = o.id
                    join payment_method m on m.id = pay.payment_method_id
                    where o.tenant_id = $1 and o.status = 'completed'
                    """).CompletedSales(c).Push(" group by m.id, m.name");
                foreach (var each in await c.Rows(sql))
                {
                    lines.Add(new Line(Cells.Text(each[1])) { Count = Cells.Long(each[2]), Total = Cells.Dec(each[3]) });
                }
                break;
            }
            default:
            {
                var sql = c.Sql("""
                    select o.completed_at, o.seller_id, o.customer_name, o.total, o.total_cost
                    from sales_order o where o.tenant_id = $1 and o.status = 'completed'
                    """).CompletedSales(c);
                var index = new Dictionary<string, Line>();
                foreach (var each in await c.Rows(sql))
                {
                    var date = Clock.Day((DateTime)each[0]!);
                    var key = groupBy switch
                    {
                        "seller" => Cells.Text(each[1]),
                        "customer" => Cells.Text(each[2]),
                        _ => date.ToString("yyyy-MM-dd"),
                    };
                    if (!index.TryGetValue(key, out var line))
                    {
                        var text = groupBy switch
                        {
                            "seller" => Cells.Uuid(each[1]) is { } seller ? (await c.UserName(seller))! : "Sem vendedor",
                            "customer" => Cells.StringOr(each[2], "Consumidor final"),
                            _ => Cells.Day(date),
                        };
                        line = new Line(text) { Day = date };
                        index[key] = line;
                        lines.Add(line);
                    }
                    line.Count++;
                    line.Total += Cells.Dec(each[3]);
                    line.Cost = (line.Cost ?? 0m) + Cells.Dec(each[4]);
                }
                break;
            }
        }
        lines = groupBy == "day" ? lines.OrderBy(l => l.Day).ToList() : lines.OrderByDescending(l => l.Total).ToList();
        var rows = new List<ReportRow>();
        foreach (var l in lines)
        {
            var row = ReportRow.Of("label", l.Label, "count", l.Count, "quantity", l.Quantity, "total", l.Total);
            if (cost && l.Cost is { } spent)
            {
                var margin = l.Total - spent;
                row["cost"] = spent;
                row["margin"] = margin;
                row["marginPercent"] = l.Total != 0 ? Cells.PercentOf(margin, l.Total) : null;
            }
            rows.Add(row);
        }
        var columns = cost ? c.Columns.ToList() : Without(c.Columns, "cost", "margin", "marginPercent");
        columns[0] = new Column("label", title);
        return new ReportData(columns, rows);
    }

    /// <summary>
    /// Each sale issued in the period with its customer, seller, payment methods, discount and
    /// total. Without sales.view_all, only the user's own sales
    /// </summary>
    public static async Task<ReportData> Orders(ReportContext c)
    {
        c.Filter("Situação", Label("salesOrderStatus", c.String("status")));
        c.Filter("Vendedor", await c.UserName(c.Uuid("sellerId")));
        c.Filter("Cliente", await c.NameOf("partner", "customerId"));
        c.Filter("Loja", await c.NameOf("store", "storeId"));
        var sellerId = c.Can(SalesViewAll) ? c.Uuid("sellerId") : c.UserId;
        var sql = c.Sql("""
            select o.id, o.code, o.issue_date, o.customer_name, o.seller_id, o.status, o.discount_amount, o.total
            from sales_order o where o.tenant_id = $1
            """);
        sql.And("o.issue_date >= ?", c.Date("dateFrom")).And("o.issue_date <= ?", c.Date("dateTo"))
            .And("o.status = ?", c.String("status")).And("o.seller_id = ?", sellerId)
            .And("o.customer_id = ?", c.Uuid("customerId")).And("o.store_id = ?", c.Uuid("storeId"))
            .Push(" order by o.issue_date, o.number");
        var orders = await c.Rows(sql);
        var methods = new Dictionary<Guid, List<string>>();
        if (orders.Count > 0)
        {
            var ids = orders.Select(o => Cells.Uuid(o[0])).OfType<Guid>().ToArray();
            var payments = c.Sql("""
                select p.sales_order_id, m.name from sales_order_payment p join payment_method m
                on m.id = p.payment_method_id where p.tenant_id = $1 and p.sales_order_id = any(
                """).Value(ids).Push(") order by m.sort_order");
            foreach (var r in await c.Rows(payments))
            {
                if (Cells.Uuid(r[0]) is not { } order || r[1] is not string text)
                {
                    continue;
                }
                var list = methods.TryGetValue(order, out var l) ? l : methods[order] = [];
                if (!list.Contains(text))
                {
                    list.Add(text);
                }
            }
        }
        var rows = new List<ReportRow>();
        foreach (var order in orders)
        {
            var names = Cells.Uuid(order[0]) is { } id && methods.TryGetValue(id, out var list) ? string.Join(", ", list) : "";
            rows.Add(ReportRow.Of("code", order[1], "issueDate", order[2], "customer", Cells.StringOr(order[3], "Consumidor final"),
                "seller", await c.UserName(Cells.Uuid(order[4])), "status", LabelOf("salesOrderStatus", order[5]), "methods", names,
                "discount", order[6], "total", order[7]));
        }
        return new ReportData(c.Columns, rows);
    }

    private sealed class Earned(string person, string role)
    {
        public string Person { get; } = person;
        public string Role { get; } = role;
        public HashSet<Guid> Documents { get; } = [];
        public decimal Base { get; private set; }
        public decimal Commission { get; private set; }

        public void Add(Guid? document, decimal amount, decimal percent)
        {
            if (document is { } d)
            {
                Documents.Add(d);
            }
            Base += amount;
            Commission += Math.Round(amount * percent / 100, 6, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>
    /// Of the sellers, over the net items of their completed sales (the item's percentage, or
    /// the member's when the item has none); of the technicians, over the service items of the
    /// orders delivered, with the member's percentage. Without sales.view_all, only the user's
    /// own sales; without service_orders.view_all, only the user's own orders (API-15)
    /// </summary>
    public static async Task<ReportData> Commissions(ReportContext c)
    {
        var ofSeller = c.Can(SalesViewAll) ? c.Uuid("userId") : c.UserId;
        var ofTechnician = c.Can("service_orders.view_all") ? c.Uuid("userId") : c.UserId;
        c.Filter("Pessoa", await c.UserName(c.Uuid("userId")));
        var percents = new Dictionary<Guid, decimal>();
        foreach (var r in await c.Rows(c.Sql("select user_id, commission_percent from membership where tenant_id = $1")))
        {
            if (Cells.Uuid(r[0]) is { } id)
            {
                percents[id] = Cells.Dec(r[1]);
            }
        }
        var lines = new List<Earned>();
        var index = new Dictionary<string, Earned>();
        async Task<Earned> Of(string role, Guid user)
        {
            var key = role + "/" + user;
            if (!index.TryGetValue(key, out var e))
            {
                e = new Earned((await c.UserName(user))!, role);
                index[key] = e;
                lines.Add(e);
            }
            return e;
        }
        var sales = c.Sql("""
            select o.seller_id, o.id, i.total - i.apportioned_discount, i.commission_percent
            from sales_order o join sales_order_item i on i.sales_order_id = o.id
            where o.tenant_id = $1 and o.status = 'completed' and o.seller_id is not null
            """).And("o.completed_at >= ?", c.Start).And("o.completed_at < ?", c.End).And("o.seller_id = ?", ofSeller);
        foreach (var each in await c.Rows(sales))
        {
            var seller = Cells.Uuid(each[0])!.Value;
            var percent = Cells.Number(each[3], out var p) && p > 0 ? p : percents.GetValueOrDefault(seller);
            (await Of("Vendedor", seller)).Add(Cells.Uuid(each[1]), Cells.Dec(each[2]), percent);
        }
        var services = c.Sql("""
            select coalesce(i.technician_id, o.technician_id), o.id, i.total from service_order o
            join service_order_item i on i.service_order_id = o.id where o.tenant_id = $1
            and o.status = 'delivered' and i.kind = 'service' and coalesce(i.technician_id, o.technician_id) is not null
            """).And("o.delivered_at >= ?", c.Start).And("o.delivered_at < ?", c.End)
            .And("coalesce(i.technician_id, o.technician_id) = ?", ofTechnician);
        foreach (var each in await c.Rows(services))
        {
            var technician = Cells.Uuid(each[0])!.Value;
            (await Of("Técnico", technician)).Add(Cells.Uuid(each[1]), Cells.Dec(each[2]), percents.GetValueOrDefault(technician));
        }
        var rows = lines.OrderBy(l => l.Person, StringComparer.Ordinal).ThenBy(l => l.Role, StringComparer.Ordinal).Select(l =>
        {
            var commission = Cells.Fix(l.Commission, 2);
            return ReportRow.Of("person", l.Person, "role", l.Role, "documents", (long)l.Documents.Count, "base", l.Base,
                "percent", l.Base != 0 ? Cells.PercentOf(commission, l.Base) : null, "commission", commission);
        }).ToList();
        return new ReportData(c.Columns, rows);
    }

    private static string Duration(long seconds)
    {
        var hours = seconds / 3600;
        return hours >= 24 ? $"{hours / 24} d {hours % 24} h" : $"{hours} h {seconds % 3600 / 60} min";
    }

    /// <summary>
    /// The orders opened in the period by status, with their totals; the mean time from
    /// opening to completion and the revenue of the delivered ones. Without
    /// service_orders.view_all, only the technician's own orders
    /// </summary>
    public static async Task<ReportData> ServiceOrders(ReportContext c)
    {
        c.Filter("Técnico", await c.UserName(c.Uuid("technicianId")));
        var technician = c.Can("service_orders.view_all") ? c.Uuid("technicianId") : c.UserId;
        var sql = c.Sql("select o.status, o.total, o.opened_at, o.completed_at from service_order o where o.tenant_id = $1")
            .And("o.opened_at >= ?", c.Start).And("o.opened_at < ?", c.End).And("o.technician_id = ?", technician);
        var statuses = EnumCatalog.Values("serviceOrderStatus");
        var counts = new long[statuses.Count];
        var totals = new decimal[statuses.Count];
        long seconds = 0, timed = 0, delivered = 0;
        var revenue = 0m;
        foreach (var each in await c.Rows(sql))
        {
            var status = each[0] as string;
            var total = Cells.Dec(each[1]);
            var at = statuses.ToList().IndexOf(status ?? "");
            if (at >= 0)
            {
                counts[at]++;
                totals[at] += total;
            }
            if (each[2] is DateTime opened && each[3] is DateTime completed)
            {
                seconds += (long)(completed - opened).TotalSeconds;
                timed++;
            }
            if (status == "delivered")
            {
                revenue += total;
                delivered++;
            }
        }
        var rows = new List<ReportRow>();
        for (var i = 0; i < statuses.Count; i++)
        {
            if (counts[i] > 0)
            {
                rows.Add(ReportRow.Of("status", EnumCatalog.Label("serviceOrderStatus", statuses[i]), "count", counts[i], "total", totals[i]));
            }
        }
        var notes = new List<string>();
        if (timed > 0)
        {
            var noun = timed == 1 ? "OS concluída" : "OS concluídas";
            notes.Add($"Tempo médio de atendimento (abertura à conclusão): {Duration(seconds / timed)} em {timed} {noun}");
        }
        notes.Add($"Faturamento das entregues: {Cells.Brl(revenue)} em {delivered} OS");
        return new ReportData(c.Columns, rows, notes);
    }
}
