using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static StockLine[] ExtractStockLines(CrudRecord order)
    {
        var itemSpec = OrderSpec.Children[0];
        return order.Children[0]
            .Select(r => new StockLine(
                (Guid)r.Get(itemSpec, "productId")!,
                (decimal)r.Get(itemSpec, "quantity")!,
                Lots: StockService.ItemLots(itemSpec, r)))
            .ToArray();
    }

    private static async Task MoveSaleStockAsync(DbWriteTx tx, CrudRecord order, string status,
        ValidatedSale? validated, bool allowNegativeStock, CancellationToken ct)
    {
        var id = order.Id!.Value;
        var warehouseId = order.GetGuid("warehouseId")!.Value;
        var offlineAt = order.GetInstant("offlineAt");
        var products = validated?.Products ?? await StockService.CheckItemLotsAsync(tx, order, 0, required: true, ct);
        var lines = ExtractStockLines(order);

        // A confirmed order already holds these units. Release its reservation before the final debit.
        if (status == "confirmed")
            await StockService.ReleaseAsync(tx, warehouseId, lines, ct);

        var allowNegative = offlineAt.HasValue || allowNegativeStock;
        var moved = await StockService.MoveLinesAsync(
            tx, warehouseId, StockService.DirectionOut,
            new StockMoveSource("sale", "sales_order", id), lines, allowNegative, ct, products);

        var itemSpec = OrderSpec.Children[0];
        var totalCost = 0m;
        var wentNegative = false;
        for (var i = 0; i < order.Children[0].Count; i++)
        {
            var unitCost = moved[i]?.UnitCost ?? 0m;
            if (moved[i] is not null && moved[i]!.BalanceAfter < 0m) wentNegative = true;
            var qty = (decimal)order.Children[0][i].Get(itemSpec, "quantity")!;
            order.Children[0][i].Set(itemSpec, "unitCost", unitCost);
            totalCost += FinanceLedgerService.Scale2(qty * unitCost);
        }
        order.Set("totalCost", FinanceLedgerService.Scale2(totalCost));
        if (offlineAt.HasValue && wentNegative)
            order.Set("stockReview", true);
    }
}
