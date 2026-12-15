using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Features.Reports;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Dashboard;

/// <summary>A period of days, both included</summary>
public readonly record struct Period(DateOnly From, DateOnly To)
{
    /// <summary>The period of the same length right before</summary>
    public Period Previous()
    {
        var days = To.DayNumber - From.DayNumber + 1;
        return new Period(From.AddDays(-days), From.AddDays(-1));
    }

    public static Period Of(QueryParams query, string fallback)
    {
        var today = Clock.Today();
        Period Since(int days) => new(today.AddDays(-days), today);
        switch (query.Get("period") ?? fallback)
        {
            case "today":
                return Since(0);
            case "7d":
                return Since(6);
            case "30d":
                return Since(29);
            case "month":
                return new Period(today.AddDays(1 - today.Day), today);
            case "custom":
                DateOnly Date(string name) => DateOnly.TryParseExact(query.Get(name) ?? "", "yyyy-MM-dd", out var d)
                    ? d
                    : throw Problem.Invalid(name, "Informe a data (AAAA-MM-DD).").ToException();
                var from = Date("dateFrom");
                var to = Date("dateTo");
                if (to < from || to.DayNumber - from.DayNumber >= 366)
                {
                    throw Problem.Invalid("dateTo", "Período inválido (até 366 dias).").ToException();
                }
                return new Period(from, to);
        }
        throw Problem.Invalid("period", "Use today, 7d, 30d, month ou custom.").ToException();
    }
}

/// <summary>
/// The dashboard (04 §12.1): the sales of the period against the previous one, the open
/// service orders, what is due today and overdue, the balances, the low stock and the top
/// products; and the sales over time. The same visibility as the screens: without
/// sales.view_all only the user's sales, without service_orders.view_all only their orders;
/// titles and balances only with their read permissions.
/// </summary>
public static class Dashboards
{
    public static readonly string[] OpenOrders = ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"];

    /// <summary>The completed sales of the period: in the store; without sales.view_all, the user's</summary>
    public static ReportSql Sales(SqlReader reader, Caller caller, string select, Period p, Guid? store) =>
        reader.Sql(select + " where o.tenant_id = $1 and o.status = 'completed'")
            .And("o.completed_at >= ?", Clock.StartOfDay(p.From)).And("o.completed_at < ?", Clock.StartOfDay(p.To.AddDays(1)))
            .InStores("o.store_id", caller, store).And("o.seller_id = ?", caller.Can("sales.view_all") ? null : caller.UserId);

    /// <summary>The column in the store asked for, else in the stores of the caller's membership (all when unrestricted)</summary>
    public static ReportSql InStores(this ReportSql sql, string column, Caller caller, Guid? store, bool orNull = false)
    {
        var open = orNull ? " and (" : " and ";
        var close = orNull ? $" or {column} is null)" : "";
        if (store is { } one)
        {
            return sql.Push(open + column + " = ").Value(one).Push(close);
        }
        return caller.StoreScope() is { } scope ? sql.Push(open + column + " = any(").Value(scope.ToArray()).Push(")" + close) : sql;
    }

    public static async Task<(Caller Caller, Guid? Store, QueryParams Query)> Start(IEndpoint endpoint)
    {
        var caller = await endpoint.Caller("dashboard.read");
        var query = QueryParams.Of(endpoint.HttpContext.Request);
        var store = query.Uuid("storeId");
        if (store is { } asked)
        {
            caller.RequireStore(asked);
        }
        return (caller, store, query);
    }
}

/// <summary>GET /v1/dashboard/summary?period=today|7d|30d|month|custom&amp;storeId=</summary>
public sealed class DashboardSummary(AppDbContext db, AppSettings settings) : EndpointWithoutRequest<JsonObject>
{
    public override void Configure()
    {
        Get("/v1/dashboard/summary");
    }

    private sealed record Figures(long Count, decimal Total)
    {
        public JsonObject Json() => new()
        {
            ["count"] = Count,
            ["total"] = JsonConventions.Scaled(Total, 2),
            ["averageTicket"] = JsonConventions.Scaled(Count > 0 ? Cells.Fix(Total / Count, 2) : 0, 2),
        };
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, store, query) = await Dashboards.Start(this);
        var current = Period.Of(query, "today");
        await using var reader = new SqlReader(db, settings.TenantSqlCheck);
        await reader.Begin(ct);
        // Every figure in one round trip: the statements first, by what the caller may see, then their rows
        var sqls = new List<ReportSql>();
        int Add(ReportSql sql)
        {
            sqls.Add(sql);
            return sqls.Count - 1;
        }
        ReportSql SalesOf(Period p) => Dashboards.Sales(reader, caller, "select count(*), coalesce(sum(o.total), 0) from sales_order o", p, store);
        // Without sales.read, no figure of the sales
        var sales = caller.Can("sales.read");
        var nowAt = sales ? Add(SalesOf(current)) : -1;
        var beforeAt = sales ? Add(SalesOf(current.Previous())) : -1;
        var titles = caller.Can("financial_titles.read");
        var (receivableAt, payableAt) = titles ? (Add(Due(reader, "receivable")), Add(Due(reader, "payable"))) : (-1, -1);
        var accountsAt = -1;
        if (caller.Can("financial_accounts.read"))
        {
            accountsAt = Add(reader.Sql("select id, name, kind, current_balance from financial_account where tenant_id = $1 and active")
                .InStores("store_id", caller, store, orNull: true).Push(" order by name"));
        }
        var ordersAt = -1;
        if (caller.Can("service_orders.read"))
        {
            var sql = reader.Sql("select status, count(*) from service_order where tenant_id = $1 and status = any(")
                .Value(Dashboards.OpenOrders).Push(")").InStores("store_id", caller, store);
            if (!caller.Can("service_orders.view_all"))
            {
                sql.Push(" and (technician_id = ").Value(caller.UserId).Push(" or attendant_id = ").Value(caller.UserId).Push(")");
            }
            ordersAt = Add(sql.Push(" group by status"));
        }
        var lowAt = !caller.Can("stock.read") && !caller.Can("products.read") ? -1 : Add(reader.Sql("""
            select count(*) from product p where p.tenant_id = $1 and p.active and p.controls_stock
            and p.kind = 'product' and p.min_stock > 0 and p.min_stock > coalesce((select sum(b.quantity - b.reserved_quantity)
            from stock_balance b join warehouse w on w.id = b.warehouse_id
            where b.tenant_id = $1 and b.product_id = p.id
            """).InStores("w.store_id", caller, store).Push("), 0)"));
        // The sales made offline that took more stock than there was, not checked yet (12 §4.2)
        var reviewAt = !sales ? -1 : Add(reader.Sql("select count(*) from sales_order o where o.tenant_id = $1 and o.stock_review and o.status <> 'cancelled'")
            .InStores("o.store_id", caller, store).And("o.seller_id = ?", caller.Can("sales.view_all") ? null : caller.UserId));
        var topAt = !sales ? -1 : Add(Dashboards.Sales(reader, caller, """
            select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount)
            from sales_order o join sales_order_item i on i.sales_order_id = o.id join product p on p.id = i.product_id
            """, current, store).Push(" group by p.id, p.sku, p.name order by 5 desc, p.name limit 5"));
        var rows = await reader.Batch(sqls, ct);

        Figures FiguresAt(int at) => at < 0 ? new(0, 0) : new(Cells.Long(rows[at][0][0]), Cells.Fix(Cells.Dec(rows[at][0][1]), 2));
        var now = FiguresAt(nowAt);
        var before = FiguresAt(beforeAt);
        JsonNode? change = before.Total != 0 ? JsonConventions.Scaled(Cells.PercentOf(now.Total - before.Total, before.Total), 2) : null;
        JsonNode? DueAt(int at) => at < 0 ? null : new JsonObject
        {
            ["today"] = JsonConventions.Scaled(Cells.Dec(rows[at][0][0]), 2),
            ["overdue"] = JsonConventions.Scaled(Cells.Dec(rows[at][0][1]), 2),
        };
        JsonNode? accounts = accountsAt < 0 ? null : new JsonArray(rows[accountsAt].Select(r => (JsonNode)new JsonObject
        {
            ["id"] = Cells.Json(r[0]), ["name"] = Cells.Json(r[1]), ["kind"] = Cells.Json(r[2]),
            ["balance"] = JsonConventions.Scaled(Cells.Dec(r[3]), 2),
        }).ToArray());
        JsonNode? orders = null;
        if (ordersAt >= 0)
        {
            var counts = rows[ordersAt].ToDictionary(r => (string)r[0]!, r => Cells.Long(r[1]));
            orders = new JsonArray(Dashboards.OpenOrders.Select(s => (JsonNode)new JsonObject
            {
                ["status"] = s, ["count"] = counts.GetValueOrDefault(s),
            }).ToArray());
        }
        var products = topAt < 0 ? [] : new JsonArray(rows[topAt].Select(r => (JsonNode)new JsonObject
        {
            ["productId"] = Cells.Json(r[0]), ["sku"] = Cells.Json(r[1]), ["name"] = Cells.Json(r[2]),
            ["quantity"] = JsonConventions.Scaled(Cells.Dec(r[3]), 4), ["total"] = JsonConventions.Scaled(Cells.Dec(r[4]), 2),
        }).ToArray());
        await Send.OkAsync(new JsonObject
        {
            ["dateFrom"] = current.From.ToString("yyyy-MM-dd"),
            ["dateTo"] = current.To.ToString("yyyy-MM-dd"),
            ["sales"] = new JsonObject { ["current"] = now.Json(), ["previous"] = before.Json(), ["totalChangePercent"] = change },
            ["serviceOrders"] = orders,
            ["receivable"] = DueAt(receivableAt),
            ["payable"] = DueAt(payableAt),
            ["accounts"] = accounts,
            ["lowStock"] = lowAt < 0 ? 0 : Cells.Long(rows[lowAt][0][0]),
            ["salesToReview"] = reviewAt < 0 ? 0 : Cells.Long(rows[reviewAt][0][0]),
            ["topProducts"] = products,
        }, ct);
    }

    /// <summary>What is due today and what is overdue, of the open installments of the kind</summary>
    private static ReportSql Due(SqlReader reader, string kind)
    {
        var today = Clock.Today();
        return reader.Sql("select coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date = ").Value(today)
            .Push("), 0), coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date < ").Value(today).Push("""
                ), 0) from financial_title t join financial_installment i on i.title_id = t.id
                where t.tenant_id = $1 and i.status in ('open', 'partial') and t.kind =
                """).Push(" ").Value(kind).Push(" and i.due_date <= ").Value(today);
    }
}

/// <summary>GET /v1/dashboard/sales-chart?period=&amp;groupBy=day|week|month: every bucket of the period, also the ones without sales</summary>
public sealed class DashboardSalesChart(AppDbContext db, AppSettings settings) : EndpointWithoutRequest<JsonArray>
{
    public override void Configure()
    {
        Get("/v1/dashboard/sales-chart");
    }

    private static DateOnly Bucket(DateOnly day, string by) => by switch
    {
        "week" => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
        "month" => day.AddDays(1 - day.Day),
        _ => day,
    };

    private static DateOnly Next(DateOnly day, string by) => by switch
    {
        "week" => day.AddDays(7),
        "month" => day.AddMonths(1),
        _ => day.AddDays(1),
    };

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, store, query) = await Dashboards.Start(this);
        var current = Period.Of(query, "30d");
        var by = query.Get("groupBy") ?? "day";
        if (by is not ("day" or "week" or "month"))
        {
            throw Problem.Invalid("groupBy", "Use day, week ou month.").ToException();
        }
        var days = new List<DateOnly>();
        var counts = new Dictionary<DateOnly, long>();
        var totals = new Dictionary<DateOnly, decimal>();
        for (var day = Bucket(current.From, by); day <= current.To; day = Next(day, by))
        {
            days.Add(day);
            counts[day] = 0;
            totals[day] = 0;
        }
        // One statement: no transaction. Grouped by the day in Brasília (UTC-3) in the database, a
        // row per day instead of one per sale
        await using (var reader = new SqlReader(db, settings.TenantSqlCheck))
        {
            if (!caller.Can("sales.read"))
            {
                goto answer;
            }
            var sql = Dashboards.Sales(reader, caller,
                "select (o.completed_at at time zone 'UTC' - interval '3 hours')::date, count(*), coalesce(sum(o.total), 0) from sales_order o",
                current, store).Push(" group by 1");
            foreach (var r in await reader.Rows(sql, ct))
            {
                var day = Bucket((DateOnly)r[0]!, by);
                if (totals.ContainsKey(day))
                {
                    counts[day] += Cells.Long(r[1]);
                    totals[day] += Cells.Dec(r[2]);
                }
            }
        }
    answer:
        await Send.OkAsync(new JsonArray(days.Select(d => (JsonNode)new JsonObject
        {
            ["date"] = d.ToString("yyyy-MM-dd"),
            ["count"] = counts[d],
            ["total"] = JsonConventions.Scaled(Cells.Fix(totals[d], 2), 2),
        }).ToArray()), ct);
    }
}
