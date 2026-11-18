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
            .And("o.store_id = ?", store).And("o.seller_id = ?", caller.Can("sales.view_all") ? null : caller.UserId);

    public static async Task<(Caller Caller, Guid? Store, QueryParams Query)> Start(IEndpoint endpoint)
    {
        var caller = await endpoint.Caller("dashboard.read");
        var query = QueryParams.Of(endpoint.HttpContext.Request);
        return (caller, query.Uuid("storeId"), query);
    }
}

/// <summary>GET /v1/dashboard/summary?period=today|7d|30d|month|custom&amp;storeId=</summary>
public sealed class DashboardSummary(AppDbContext db, AppSettings settings) : EndpointWithoutRequest<JsonObject>
{
    public override void Configure()
    {
        Get("/v1/dashboard/summary");
        AllowAnonymous();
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
        async Task<Figures> FiguresOf(Period p)
        {
            var row = (await reader.Rows(Dashboards.Sales(reader, caller, "select count(*), coalesce(sum(o.total), 0) from sales_order o", p, store), ct))[0];
            return new Figures(Cells.Long(row[0]), Cells.Fix(Cells.Dec(row[1]), 2));
        }
        var now = await FiguresOf(current);
        var before = await FiguresOf(current.Previous());
        JsonNode? change = before.Total != 0 ? JsonConventions.Scaled(Cells.PercentOf(now.Total - before.Total, before.Total), 2) : null;
        JsonNode? receivable = null, payable = null, accounts = null, orders = null;
        if (caller.Can("financial_titles.read"))
        {
            receivable = await Due(reader, "receivable", ct);
            payable = await Due(reader, "payable", ct);
        }
        if (caller.Can("financial_accounts.read"))
        {
            var sql = reader.Sql("select id, name, kind, current_balance from financial_account where tenant_id = $1 and active");
            if (store is { } s)
            {
                sql.Push(" and (store_id = ").Value(s).Push(" or store_id is null)");
            }
            sql.Push(" order by name");
            accounts = new JsonArray((await reader.Rows(sql, ct)).Select(r => (JsonNode)new JsonObject
            {
                ["id"] = Cells.Json(r[0]), ["name"] = Cells.Json(r[1]), ["kind"] = Cells.Json(r[2]),
                ["balance"] = JsonConventions.Scaled(Cells.Dec(r[3]), 2),
            }).ToArray());
        }
        if (caller.Can("service_orders.read"))
        {
            var sql = reader.Sql("select status, count(*) from service_order where tenant_id = $1 and status = any(")
                .Value(Dashboards.OpenOrders).Push(")").And("store_id = ?", store);
            if (!caller.Can("service_orders.view_all"))
            {
                sql.Push(" and (technician_id = ").Value(caller.UserId).Push(" or attendant_id = ").Value(caller.UserId).Push(")");
            }
            sql.Push(" group by status");
            var counts = (await reader.Rows(sql, ct)).ToDictionary(r => (string)r[0]!, r => Cells.Long(r[1]));
            orders = new JsonArray(Dashboards.OpenOrders.Select(s => (JsonNode)new JsonObject
            {
                ["status"] = s, ["count"] = counts.GetValueOrDefault(s),
            }).ToArray());
        }
        var low = reader.Sql("""
            select count(*) from product p where p.tenant_id = $1 and p.active and p.controls_stock
            and p.kind = 'product' and p.min_stock > 0 and p.min_stock > coalesce((select sum(b.quantity - b.reserved_quantity)
            from stock_balance b join warehouse w on w.id = b.warehouse_id
            where b.tenant_id = $1 and b.product_id = p.id
            """).And("w.store_id = ?", store).Push("), 0)");
        var lowStock = Cells.Long(await reader.Scalar(low, ct));
        var top = Dashboards.Sales(reader, caller, """
            select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount)
            from sales_order o join sales_order_item i on i.sales_order_id = o.id join product p on p.id = i.product_id
            """, current, store).Push(" group by p.id, p.sku, p.name order by 5 desc, p.name limit 5");
        var products = new JsonArray((await reader.Rows(top, ct)).Select(r => (JsonNode)new JsonObject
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
            ["receivable"] = receivable,
            ["payable"] = payable,
            ["accounts"] = accounts,
            ["lowStock"] = lowStock,
            ["topProducts"] = products,
        }, ct);
    }

    /// <summary>What is due today and what is overdue, of the open installments of the kind</summary>
    private static async Task<JsonNode> Due(SqlReader reader, string kind, CancellationToken ct)
    {
        var today = Clock.Today();
        var sql = reader.Sql("select coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date = ").Value(today)
            .Push("), 0), coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date < ").Value(today).Push("""
                ), 0) from financial_title t join financial_installment i on i.title_id = t.id
                where t.tenant_id = $1 and i.status in ('open', 'partial') and t.kind =
                """).Push(" ").Value(kind).Push(" and i.due_date <= ").Value(today);
        var row = (await reader.Rows(sql, ct))[0];
        return new JsonObject
        {
            ["today"] = JsonConventions.Scaled(Cells.Dec(row[0]), 2),
            ["overdue"] = JsonConventions.Scaled(Cells.Dec(row[1]), 2),
        };
    }
}

/// <summary>GET /v1/dashboard/sales-chart?period=&amp;groupBy=day|week|month: every bucket of the period, also the ones without sales</summary>
public sealed class DashboardSalesChart(AppDbContext db, AppSettings settings) : EndpointWithoutRequest<JsonArray>
{
    public override void Configure()
    {
        Get("/v1/dashboard/sales-chart");
        AllowAnonymous();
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
        await using (var reader = new SqlReader(db, settings.TenantSqlCheck))
        {
            await reader.Begin(ct);
            var sql = Dashboards.Sales(reader, caller,
                "select o.completed_at, count(*), coalesce(sum(o.total), 0) from sales_order o", current, store)
                .Push(" group by o.completed_at");
            foreach (var r in await reader.Rows(sql, ct))
            {
                var day = Bucket(DateOnly.FromDateTime(((DateTime)r[0]!).AddHours(-3)), by);
                if (totals.ContainsKey(day))
                {
                    counts[day] += Cells.Long(r[1]);
                    totals[day] += Cells.Dec(r[2]);
                }
            }
        }
        await Send.OkAsync(new JsonArray(days.Select(d => (JsonNode)new JsonObject
        {
            ["date"] = d.ToString("yyyy-MM-dd"),
            ["count"] = counts[d],
            ["total"] = JsonConventions.Scaled(Cells.Fix(totals[d], 2), 2),
        }).ToArray()), ct);
    }
}
