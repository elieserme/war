using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    /// <summary>Starts a query for financial records in the current scope.</summary>
    private IQueryable<T> Finance<T>() where T : FinanceRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == Company);

    /// <summary>Tracks a new financial record in this unit of work.</summary>
    private T Book<T>(T x) where T : FinanceRow
    {
        x.TenantId = Tenant;
        x.CompanyId = Company;
        db.Add(x);
        return x;
    }

    /// <summary>Restricts financial accounts to those available to the caller.</summary>
    private IQueryable<FinanceAccount> Accounts() => Finance<FinanceAccount>()
        .Where(x => x.StoreId == null ? allStores : stores.Any(s => s.Id == x.StoreId));

    /// <summary>Queries obligations visible within the permitted stores.</summary>
    private IQueryable<FinanceTitle> Obligations() => Finance<FinanceTitle>()
        .Where(x => x.StoreId == null ? allStores : stores.Any(s => s.Id == x.StoreId));

    /// <summary>Resolves the account used for a settlement.</summary>
    private async Task<FinanceAccount> Bank(Guid id, bool active = true)
    {
        var bank = await Accounts().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        if (active && !bank.Active) throw Conflict("account_inactive");
        return bank;
    }

    /// <summary>Checks whether the caller may operate on the specified store.</summary>
    private async Task StoreAccess(Guid? store)
    {
        if (store == null ? !allStores : !await stores.AnyAsync(x => x.Id == store, Ct)) throw Missing();
    }

    /// <summary>Validates the accounting dimensions attached to a posting.</summary>
    private async Task Dimensions(string kind, Guid? category, Guid? center)
    {
        if (category != null && !await Finance<FinanceCategory>().AnyAsync(x =>
            x.Active && x.Id == category && x.Kind == kind, Ct)) throw Invalid("categoryId");
        if (center != null && !await Finance<CostCenter>().AnyAsync(x => x.Active && x.Id == center, Ct))
            throw Invalid("costCenterId");
    }

    /// <summary>Projects account details and balances for the client.</summary>
    private static object AccountView(FinanceAccount a, decimal delta) => new
    {
        a.Id, a.Name, a.Kind, a.StoreId, a.Active, a.BankName, a.BankCode, a.Agency, a.AccountNumber, a.PixKey,
        a.OpeningDate, openingBalance = Money(a.OpeningBalance), currentBalance = Money(a.OpeningBalance + delta)
    };

    /// <summary>Lists the requested financial catalog resource.</summary>
    internal async Task<IResult> FinanceList<T>(string permission, Guid? id = null) where T : FinanceRow
    {
        Require(permission + ".read");
        var q = typeof(T) == typeof(FinanceAccount) ? (IQueryable<T>)Accounts() : Finance<T>();
        if (id != null) q = q.Where(x => x.Id == id);
        if (Query("code") is string code && typeof(T) != typeof(FinanceAccount))
            q = q.Where(x => EF.Property<string>(x, "Code") == code);
        if (Query("kind") is string kind && typeof(T) != typeof(CostCenter))
            q = q.Where(x => EF.Property<string>(x, "Kind") == kind);
        if (bool.TryParse(Query("active"), out var active)) q = q.Where(x => EF.Property<bool>(x, "Active") == active);
        var rows = id == null ? await QueryPageAsync(q.OrderBy(x => x.Id)) : await q.ToArrayAsync(Ct);
        object[] result = rows;
        if (typeof(T) == typeof(FinanceAccount))
        {
            var ids = rows.Select(x => x.Id).ToArray();
            var sums = await Finance<CashEntry>().Where(x => ids.Contains(x.AccountId)).GroupBy(x => x.AccountId)
                .Select(g => new { Id = g.Key, Amount = g.Sum(x => x.Delta) }).ToDictionaryAsync(x => x.Id, x => x.Amount, Ct);
            result = rows.Cast<FinanceAccount>().Select(x => AccountView(x, sums.GetValueOrDefault(x.Id))).ToArray();
        }
        return Results.Ok(id == null ? result : result.SingleOrDefault() ?? throw Missing());
    }

    /// <summary>Validates and saves a financial catalog change.</summary>
    internal async Task<IResult> SaveFinance<T>(T body, string permission, Guid? id = null) where T : FinanceRow
    {
        Require(permission + (id == null ? ".create" : ".update"));
        await Lock();
        var old = id == null ? null : await Finance<T>().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        body.Id = id ?? Child(body.Id);
        switch (body)
        {
            case FinanceAccount a:
                await StoreAccess(a.StoreId);
                a.Name = Text(a.Name);
                if (a.Kind is not ("cash" or "checking" or "savings" or "wallet" or "credit_card" or "other")) throw Invalid("kind");
                if (a.OpeningBalance is <= -100000000000000m or >= 100000000000000m || Cents(a.OpeningBalance) != a.OpeningBalance)
                    throw Invalid("openingBalance");
                a.OpeningDate ??= (old as FinanceAccount)?.OpeningDate ?? Today;
                if (a.OpeningDate > Today) throw Invalid("openingDate");
                if (old is FinanceAccount prior)
                {
                    await StoreAccess(prior.StoreId);
                    if (a.StoreId != prior.StoreId || a.Kind != prior.Kind || a.OpeningBalance != prior.OpeningBalance ||
                        a.OpeningDate != prior.OpeningDate) throw Conflict("immutable_opening");
                }
                else if (a.OpeningBalance != 0)
                    Pair(a.Id, a.StoreId, a.OpeningDate.Value, "opening", CashCode(a.Id), "opening_equity", a.OpeningBalance);
                break;
            case FinanceCategory c:
                c.Name = Text(c.Name);
                if (c.Kind is not ("income" or "expense")) throw Invalid("kind");
                if (old is FinanceCategory prev && prev.Kind != c.Kind) throw Conflict("immutable_kind");
                var seen = new HashSet<Guid> { c.Id };
                for (var parent = c.ParentId; parent.HasValue;)
                {
                    if (!seen.Add(parent.Value) || seen.Count > 24) throw Invalid("parentId");
                    var node = await Finance<FinanceCategory>().SingleOrDefaultAsync(x => x.Id == parent && x.Kind == c.Kind && x.Active, Ct)
                        ?? throw Invalid("parentId");
                    parent = node.ParentId;
                }
                break;
            case CostCenter center: center.Name = Text(center.Name); break;
        }
        if (old == null) Book(body);
        else
        {
            body.TenantId = Tenant;
            body.CompanyId = Company;
            db.Entry(old).CurrentValues.SetValues(body);
            return Results.NoContent();
        }
        return Results.Json(body is FinanceAccount account ? AccountView(account, 0) : (object)body, statusCode: 201);
    }

    /// <summary>Assigns the business reference for a cash posting.</summary>
    private static string CashCode(Guid id) => "cash/" + id;
    /// <summary>Builds the corresponding accounting entries for a financial event.</summary>
    private void Pair(Guid source, Guid? store, DateOnly date, string kind, string debit, string credit, decimal amount)
    {
        if (amount == 0) return;
        Book(new LedgerPair { EventId = source, StoreId = store, Date = date, Kind = kind,
            ActorId = db.Scope.ActorId, CorrelationId = db.Scope.CorrelationId, Amount = Math.Abs(amount),
            Debit = amount > 0 ? debit : credit, Credit = amount > 0 ? credit : debit });
    }
}
