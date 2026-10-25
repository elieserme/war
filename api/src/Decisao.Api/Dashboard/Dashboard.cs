using Decisao.Api.Core;
using Decisao.Api.Finance;
using Decisao.Api.Registers;
using Decisao.Api.Sales;
using Decisao.Api.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Dashboard;

/// <summary>
/// The dashboard (04 §12.1): the sales of the period against the previous one, the open
/// service orders, what is due today and overdue, the balances, the low stock and the top
/// products; and the sales over time. The same visibility as the screens: without
/// sales.view_all only the user's sales, without service_orders.view_all only their
/// orders; titles and balances only with their read permissions.
/// </summary>
public sealed class DashboardEndpoints : ApiEndpoint
{
    private static readonly string[] OpenOrders = ["open", "diagnosing", "awaiting_approval", "approved", "in_progress",
        "awaiting_parts", "completed"];

    public sealed record Figures(long Count, decimal Total, decimal AverageTicket);

    public sealed record SalesFigures(Figures Current, Figures Previous, decimal? TotalChangePercent);

    public sealed record StatusCount(string Status, long Count);

    public sealed record Due(decimal Today, decimal Overdue);

    public sealed record AccountBalance(Guid Id, string? Name, string? Kind, decimal Balance);

    public sealed record TopProduct(Guid ProductId, string? Sku, string? Name, decimal Quantity, decimal Total);

    public sealed record Summary(DateOnly DateFrom, DateOnly DateTo, SalesFigures Sales, List<StatusCount>? ServiceOrders, Due? Receivable,
        Due? Payable, List<AccountBalance>? Accounts, long LowStock, List<TopProduct> TopProducts);

    public sealed record Point(DateOnly Date, long Count, decimal Total);

    public sealed record Period(DateOnly From, DateOnly To)
    {
        public DateTimeOffset Start => StockQueries.StartOfDay(From);

        public DateTimeOffset End => StockQueries.StartOfDay(To.AddDays(1));

        // The period of the same length right before
        public Period Previous()
        {
            var days = To.DayNumber - From.DayNumber + 1;
            return new Period(From.AddDays(-days), From.AddDays(-1));
        }
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/dashboard").WithTags("Dashboard");
        group.On<DashboardEndpoints>("GET", "/summary", e => e.SummaryOf()).WithQuery("storeId", "period", "dateFrom", "dateTo")
            .Produces<Summary>();
        group.On<DashboardEndpoints>("GET", "/sales-chart", e => e.SalesChart())
            .WithQuery("storeId", "period", "dateFrom", "dateTo", "groupBy").Produces<List<Point>>();
    }

    private async Task<IResult> SummaryOf()
    {
        await Require("dashboard.read");
        var storeId = QueryGuid("storeId");
        var current = PeriodOf(Query("period"), Query("dateFrom"), Query("dateTo"));
        var now = await FiguresOf(current, storeId);
        var before = await FiguresOf(current.Previous(), storeId);
        decimal? change = before.Total == 0 ? null : Math.Round((now.Total - before.Total) * 100 / before.Total, 2,
            MidpointRounding.AwayFromZero);
        var today = Clock.Today();
        var titles = await Can("financial_titles.read");
        return Core.Http.Json(new Summary(current.From, current.To, new SalesFigures(now, before, change), await ServiceOrders(storeId),
            titles ? await DueOf("receivable", today) : null, titles ? await DueOf("payable", today) : null,
            await Can("financial_accounts.read") ? await Accounts(storeId) : null, await LowStock(storeId), await Top(current, storeId)));
    }

    private async Task<IResult> SalesChart()
    {
        await Require("dashboard.read");
        var storeId = QueryGuid("storeId");
        var current = PeriodOf(Query("period") ?? "30d", Query("dateFrom"), Query("dateTo"));
        var by = Query("groupBy") ?? "day";
        if (by is not ("day" or "week" or "month"))
        {
            throw Problem.Validation("groupBy", "Use day, week ou month.");
        }
        // Every bucket of the period, also the ones without sales
        var points = new SortedDictionary<DateOnly, (long Count, decimal Total)>();
        for (var day = Bucket(current.From, by); day <= current.To; day = Next(day, by))
        {
            points[day] = (0, 0.00m);
        }
        var rows = await (await Sales(current, storeId)).Select(o => new { o.CompletedAt, o.Total }).ToListAsync();
        foreach (var row in rows)
        {
            var day = Bucket(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(row.CompletedAt!.Value, Clock.Zone).DateTime), by);
            if (points.TryGetValue(day, out var point))
            {
                points[day] = (point.Count + 1, point.Total + row.Total);
            }
        }
        return Core.Http.Json(points.Select(each => new Point(each.Key, each.Value.Count, each.Value.Total)).ToList());
    }

    private static DateOnly Bucket(DateOnly day, string by) => by switch
    {
        "week" => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
        "month" => new DateOnly(day.Year, day.Month, 1),
        _ => day,
    };

    private static DateOnly Next(DateOnly day, string by) => by switch
    {
        "week" => day.AddDays(7),
        "month" => day.AddMonths(1),
        _ => day.AddDays(1),
    };

    public static Period PeriodOf(string? period, string? dateFrom, string? dateTo)
    {
        var today = Clock.Today();
        switch (period ?? "today")
        {
            case "today":
                return new Period(today, today);
            case "7d":
                return new Period(today.AddDays(-6), today);
            case "30d":
                return new Period(today.AddDays(-29), today);
            case "month":
                return new Period(new DateOnly(today.Year, today.Month, 1), today);
            case "custom":
                var from = Date("dateFrom", dateFrom);
                var to = Date("dateTo", dateTo);
                if (to < from || to.DayNumber - from.DayNumber >= 366)
                {
                    throw Problem.Validation("dateTo", "Período inválido (até 366 dias).");
                }
                return new Period(from, to);
            default:
                throw Problem.Validation("period", "Use today, 7d, 30d, month ou custom.");
        }
    }

    private static DateOnly Date(string name, string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", out var date) ? date : throw Problem.Validation(name, "Informe a data (AAAA-MM-DD).");

    private async Task<IQueryable<SalesOrder>> Sales(Period period, Guid? storeId)
    {
        var start = period.Start;
        var end = period.End;
        var orders = Db.Set<SalesOrder>().AsNoTracking().IgnoreAutoIncludes()
            .Where(o => o.Status == "completed" && o.CompletedAt >= start && o.CompletedAt < end);
        if (storeId is not null)
        {
            orders = orders.Where(o => o.StoreId == storeId);
        }
        if (!await Can("sales.view_all"))
        {
            var user = UserId;
            orders = orders.Where(o => o.SellerId == user);
        }
        return orders;
    }

    private async Task<Figures> FiguresOf(Period period, Guid? storeId)
    {
        var orders = await Sales(period, storeId);
        var count = await orders.LongCountAsync();
        var total = Decimals.ToScale(await orders.SumAsync(o => (decimal?)o.Total) ?? 0m, 2);
        return new Figures(count, total, count == 0 ? 0.00m : Decimals.ToScale(total / count, 2));
    }

    private async Task<List<StatusCount>?> ServiceOrders(Guid? storeId)
    {
        if (!await Can("service_orders.read"))
        {
            return null;
        }
        var orders = Db.Set<Service.ServiceOrder>().AsNoTracking().IgnoreAutoIncludes().Where(o => OpenOrders.Contains(o.Status));
        if (storeId is not null)
        {
            orders = orders.Where(o => o.StoreId == storeId);
        }
        if (!await Can("service_orders.view_all"))
        {
            var user = UserId;
            orders = orders.Where(o => o.TechnicianId == user || o.AttendantId == user);
        }
        var counts = await orders.GroupBy(o => o.Status).Select(g => new { Status = g.Key!, Count = g.LongCount() })
            .ToDictionaryAsync(g => g.Status, g => g.Count);
        return OpenOrders.Select(status => new StatusCount(status, counts.GetValueOrDefault(status))).ToList();
    }

    private async Task<Due> DueOf(string kind, DateOnly today)
    {
        var rows = await (
            from t in Db.Set<FinancialTitle>().IgnoreAutoIncludes()
            from i in t.Installments
            where t.Kind == kind && (i.Status == "open" || i.Status == "partial") && i.DueDate <= today
            select new { i.DueDate, Open = i.Amount - i.PaidAmount }).ToListAsync();
        return new Due(Decimals.ToScale(rows.Where(r => r.DueDate == today).Sum(r => r.Open ?? 0m), 2),
            Decimals.ToScale(rows.Where(r => r.DueDate < today).Sum(r => r.Open ?? 0m), 2));
    }

    private async Task<List<AccountBalance>> Accounts(Guid? storeId)
    {
        var accounts = Db.Set<FinancialAccount>().AsNoTracking().Where(a => a.Active);
        if (storeId is not null)
        {
            accounts = accounts.Where(a => a.StoreId == storeId || a.StoreId == null);
        }
        return await accounts.OrderBy(a => a.Name).Select(a => new AccountBalance(a.Id, a.Name, a.Kind, a.CurrentBalance)).ToListAsync();
    }

    private async Task<long> LowStock(Guid? storeId)
    {
        var balances = from b in Db.Set<StockBalance>()
                       join w in Db.Set<Warehouse>() on b.WarehouseId equals w.Id
                       where storeId == null || w.StoreId == storeId
                       select b;
        return await Db.Set<Product>().LongCountAsync(p => p.Active && p.ControlsStock && p.Kind == "product" && p.MinStock > 0
            && p.MinStock > (balances.Where(b => b.ProductId == p.Id).Sum(b => (decimal?)(b.Quantity - b.ReservedQuantity)) ?? 0m));
    }

    private async Task<List<TopProduct>> Top(Period period, Guid? storeId)
    {
        var orders = await Sales(period, storeId);
        var rows = await (
                from o in orders
                from i in o.Items
                join p in Db.Set<Product>() on i.ProductId equals p.Id
                group new { i.Quantity, Net = i.Total - i.ApportionedDiscount } by new { p.Id, p.Sku, p.Name } into g
                select new { g.Key.Id, g.Key.Sku, g.Key.Name, Quantity = g.Sum(x => x.Quantity), Total = g.Sum(x => x.Net) })
            .OrderByDescending(r => r.Total).ThenBy(r => r.Name).Take(5).ToListAsync();
        return rows.Select(r => new TopProduct(r.Id, r.Sku, r.Name, r.Quantity ?? 0m, r.Total)).ToList();
    }
}
