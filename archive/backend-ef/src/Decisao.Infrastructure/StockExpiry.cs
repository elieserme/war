using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

public sealed record ExpiryWindow(string Scope, Guid Id, int Days);

internal static class StockExpiry
{
    internal const string Kind = "stock_expiry";

    /// <summary>Checks the expiry monitoring parameters.</summary>
    internal static bool Valid(ExpiryWindow[]? windows) => windows == null ||
        windows.Length <= 200 && windows.All(x => x != null && x.Scope is "product" or "category" &&
            x.Id != Guid.Empty && x.Days is >= 0 and <= 365) &&
        windows.DistinctBy(x => (x.Scope,x.Id)).Count() == windows.Length;

    /// <summary>Counts stock approaching expiry under the target's notification settings.</summary>
    internal static async Task<int> Count(AppDbContext db,FiscalTarget target,FiscalPreferences policy,
        DateOnly today,CancellationToken ct)
    {
        var limits = (policy.ExpiryWindows ?? []).ToDictionary(x => (x.Scope,x.Id),x => x.Days);
        var horizon = today.AddDays(Math.Max(30,limits.Values.DefaultIfEmpty(0).Max()));
        var tenant = target.TenantId;
        var company = target.CompanyId;
        var query = from balance in db.Set<LotBalance>()
                    join lot in db.Set<Lot>() on balance.LotId equals lot.Id
                    join warehouse in db.Warehouses on balance.WarehouseId equals warehouse.Id
                    join variant in db.Set<Variant>() on lot.VariantId equals variant.Id
                    join product in db.Set<Product>() on variant.ProductId equals product.Id
                    where balance.TenantId == tenant && balance.CompanyId == company && balance.Quantity > 0 &&
                        lot.TenantId == tenant && lot.CompanyId == company && lot.ExpirationDate <= horizon &&
                        warehouse.TenantId == tenant && warehouse.CompanyId == company &&
                        warehouse.StoreId == target.StoreId && !warehouse.Archived &&
                        variant.TenantId == tenant && variant.CompanyId == company && !variant.Deleted &&
                        product.TenantId == tenant && product.CompanyId == company && !product.Deleted
                    select new { lot.Id,lot.ExpirationDate,variant.ProductId,product.CategoryId };
        var count = 0;
        await foreach (var row in query.Distinct().AsAsyncEnumerable().WithCancellation(ct))
        {
            var categoryDays = limits.GetValueOrDefault(("category",row.CategoryId ?? Guid.Empty),30);
            if (row.ExpirationDate <= today.AddDays(limits.GetValueOrDefault(("product",row.ProductId),categoryDays))) count++;
        }
        return count;
    }
}
