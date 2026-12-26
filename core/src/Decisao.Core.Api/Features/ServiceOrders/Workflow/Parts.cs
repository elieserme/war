using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static StockLine[] ExtractPartLines(CrudRecord order, bool onlyNotApplied)
    {
        var itemSpec = OrderSpec.Children[1];
        return order.Children[1]
            .Where(r => r.Get(itemSpec, "kind") as string == "product" && (!onlyNotApplied || r.Get(itemSpec, "stockApplied") is not true))
            .Select(r => new StockLine(
                (Guid)r.Get(itemSpec, "productId")!,
                (decimal)r.Get(itemSpec, "quantity")!,
                Lots: StockService.ItemLots(itemSpec, r)))
            .ToArray();
    }

    private static async Task ReturnAppliedPartsAsync(DbWriteTx tx, CrudRecord order, CancellationToken ct)
    {
        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var itemSpec = OrderSpec.Children[1];
        var appliedRows = order.Children[1]
            .Where(r => r.Get(itemSpec, "kind") as string == "product" && r.Get(itemSpec, "stockApplied") is true)
            .ToList();

        if (appliedRows.Count == 0) return;

        var returnLines = appliedRows.Select(r => new StockLine(
            (Guid)r.Get(itemSpec, "productId")!,
            (decimal)r.Get(itemSpec, "quantity")!,
            (decimal?)r.Get(itemSpec, "unitCost"),
            Lots: StockService.ItemLots(itemSpec, r))).ToArray();

        await StockService.MoveLinesAsync(
            tx, warehouseId, StockService.DirectionIn,
            new StockMoveSource("service_order_return", "service_order", order.Id, LotsOptional: true),
            returnLines, allowNegative: false, ct);

        foreach (var r in appliedRows)
            r.Set(itemSpec, "stockApplied", false);
    }
}
