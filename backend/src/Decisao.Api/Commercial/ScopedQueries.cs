using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal abstract partial class CommercialService
{
    /// <summary>Starts a scoped query for the requested catalog entity.</summary>
    protected IQueryable<T> Rows<T>() where T : CatalogRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == Company && !x.Deleted);

    protected Task<Dictionary<Guid, T>> LoadRows<T>(IEnumerable<Guid> keys) where T : CatalogRow
    {
        var ids = keys.Distinct().ToArray();
        return Rows<T>().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, Ct);
    }

    /// <summary>Filters prices according to the caller's access.</summary>
    protected IQueryable<Price> VisiblePrices() => Rows<Price>()
        .Where(p => p.StoreId == null || stores.Any(s => s.Id == p.StoreId));

    /// <summary>Restricts catalog records to those visible to the current actor.</summary>
    protected IQueryable<T> Visible<T>() where T : CatalogRow => typeof(T) == typeof(Price)
        ? (IQueryable<T>)VisiblePrices() : Rows<T>();

    /// <summary>Resolves a required entity within the current catalog scope.</summary>
    protected async Task<T> Find<T>(Guid id) where T : CatalogRow =>
        await Visible<T>().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();

    /// <summary>Validates a related catalog identifier in the current scope.</summary>
    protected async Task Reference<T>(Guid? id, string field) where T : CatalogRow
    {
        if (id.HasValue && !await Rows<T>().AnyAsync(x => x.Id == id, Ct)) throw Invalid(field);
    }

    /// <summary>Tracks a new entity in the commercial unit of work.</summary>
    protected T Add<T>(T item) where T : CatalogRow
    {
        if (item.Id == Guid.Empty) item.Id = Ids.New();
        item.TenantId = Tenant;
        item.CompanyId = Company;
        db.Add(item);
        return item;
    }

    /// <summary>Starts a query for financial records in the current scope.</summary>
    protected IQueryable<T> Finance<T>() where T : FinanceRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == Company);

    /// <summary>Tracks a new financial record in this unit of work.</summary>
    protected T Book<T>(T x) where T : FinanceRow
    {
        x.TenantId = Tenant;
        x.CompanyId = Company;
        db.Add(x);
        return x;
    }

    /// <summary>Queries inventory rows inside the current company scope.</summary>
    protected IQueryable<T> Stock<T>() where T : StockRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == Company);

    /// <summary>Queries purchasing records in the current scope.</summary>
    protected IQueryable<T> Purchases<T>() where T : PurchaseRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == Company);

    /// <summary>Scopes device records to the current synchronization context.</summary>
    protected IQueryable<SyncDevice> Devices() => db.Set<SyncDevice>()
        .Where(x => x.TenantId == Tenant && x.CompanyId == Company);

    /// <summary>Queries register sessions in the permitted store scope.</summary>
    protected IQueryable<CashSession> Registers()
    {
        var all = can("cash_sessions.read_all");
        return Finance<CashSession>().Where(x => stores.Any(s => s.Id == x.StoreId) &&
            (all || x.OperatorId == db.Scope.ActorId));
    }
}
