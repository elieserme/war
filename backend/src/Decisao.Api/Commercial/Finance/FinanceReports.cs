using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class FinanceService
{
    /// <summary>Groups cash movements into the requested reporting periods.</summary>
    internal async Task<IResult> CashFlow()
    {
        Require("reports.financial");
        var (start, to) = Period();
        var store = Filter("storeId");
        var accounts = Accounts().Where(a => store == null || a.StoreId == store);
        var docs = Obligations().Where(t => store == null || t.StoreId == store);
        var entries = Finance<CashEntry>().Where(x => accounts.Any(a => a.Id == x.AccountId));
        var opening = await accounts.Where(x => x.OpeningDate <= start).SumAsync(x => x.OpeningBalance, Ct)
            + await entries.Where(e => e.Date < start).SumAsync(e => e.Delta, Ct);
        var additions = await accounts.Where(x => x.OpeningDate > start && x.OpeningDate <= to)
            .GroupBy(x => x.OpeningDate!.Value).Select(g => new { Date = g.Key, Net = g.Sum(x => x.OpeningBalance) })
            .ToDictionaryAsync(x => x.Date, x => x.Net, Ct);
        var actual = await entries.Where(x => x.Date >= start && x.Date <= to).GroupBy(x => x.Date)
            .Select(g => new { Date = g.Key, Net = g.Sum(x => x.Delta) }).ToListAsync(Ct);
        var pending = await (from i in Finance<Installment>() join t in docs on i.TitleId equals t.Id
            where !i.Cancelled && i.DueDate >= start && i.DueDate <= to && i.Amount > i.Paid + i.Credited
            select new { i.DueDate, Amount = (i.Amount - i.Paid - i.Credited) * (t.Kind == "receivable" ? 1 : -1) })
            .GroupBy(x => x.DueDate).Select(g => new { Date = g.Key, Net = g.Sum(x => x.Amount) }).ToListAsync(Ct);
        var added = additions.Values.Sum();
        var realized = actual.Sum(x => x.Net);
        var projected = pending.Sum(x => x.Net);
        var paid = actual.ToDictionary(x => x.Date, x => x.Net);
        var due = pending.ToDictionary(x => x.Date, x => x.Net);
        return Results.Ok(new { from = start, to, openingBalance = Money(opening), realizedNet = Money(realized),
            projectedNet = Money(projected), openingAdjustments = Money(added), closingBalance = Money(opening + added + realized),
            projectedBalance = Money(opening + added + realized + projected),
            days = paid.Keys.Union(due.Keys).Union(additions.Keys).Order().Select(date => new { date,
                openingAdjustment = Money(additions.GetValueOrDefault(date)), realized = Money(paid.GetValueOrDefault(date)), pending = Money(due.GetValueOrDefault(date)) }) });
    }

    /// <summary>Aggregates income and expense amounts for the operating statement.</summary>
    internal async Task<IResult> Dre()
    {
        Require("reports.financial");
        var (start, to) = Period();
        var store = Filter("storeId");
        var q = Finance<LedgerPair>().Where(x => x.Date >= start && x.Date <= to &&
            (x.StoreId == null ? allStores : stores.Any(s => s.Id == x.StoreId)) && (store == null || x.StoreId == store));
        string[] groups = ["income", "expense", "cogs", "returns", "interest", "fine", "discount", "fee"];
        var totals = await q.Where(x => groups.Contains(x.Debit) || groups.Contains(x.Credit))
            .GroupBy(x => new { x.Debit, x.Credit })
            .Select(g => new { g.Key.Debit, g.Key.Credit, Amount = g.Sum(x => x.Amount) }).ToListAsync(Ct);
        var values = groups.Select(group => new { group, value = totals.Sum(x =>
            x.Credit == group ? x.Amount : x.Debit == group ? -x.Amount : 0) }).ToArray();
        return Results.Ok(new { from = start, to, result = Money(values.Sum(x => x.value)),
            groups = values.Select(x => new { x.group, amount = Money(x.value) }) });
    }
}
