using System.Text.Json.Nodes;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    // There is no company-wide average. Only project a cost for one unambiguous store.
    /// <summary>Projects average cost only for a permitted, unambiguous store.</summary>
    private async Task ProjectCosts(IEnumerable<JsonObject> rows, Guid? variant = null)
    {
        if (!Costs) return;
        var items = rows.ToArray();
        var filter = Filter("storeId");
        var locations = await stores.Where(s => filter == null || s.Id == filter)
            .Select(s => s.Id).Take(2).ToArrayAsync(Ct);
        if (locations.Length != 1)
        {
            if (filter.HasValue) throw Missing();
            foreach (var item in items) item["averageCost"] = null;
            return;
        }
        var store = locations[0];
        var ids = items.Select(i => i["id"]!.GetValue<Guid>()).ToArray();
        var query = from v in Rows<Variant>()
                    join cost in Stock<StockCost>() on v.Id equals cost.VariantId
                    where ids.Contains(v.ProductId) && cost.StoreId == store &&
                          (variant == null ? v.IsDefault : v.Id == variant)
                    select new { v.ProductId, cost.Average };
        var averages = await query.ToDictionaryAsync(x => x.ProductId, x => x.Average, Ct);
        foreach (var item in items) item["averageCost"] = StockWire.Qty(averages.GetValueOrDefault(item["id"]!.GetValue<Guid>()));
    }
}
