using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    private static async Task UpdateOrderReceivedQuantitiesAsync(DbWriteTx tx, CallerContext caller, Guid orderId, CrudRecord receipt, int sign, CancellationToken ct)
    {
        var existingOrder = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, OrderSpec, orderId, true, ct);
        if (existingOrder is null)
        {
            if (sign < 0) return;
            throw ProblemException.Invalid("purchaseOrderId", "Pedido não encontrado.");
        }
        caller.RequireStoreAccess(existingOrder.GetGuid("storeId"));

        var order = existingOrder.Clone();
        if (sign > 0)
        {
            var orderStatus = order.GetString("status") ?? string.Empty;
            if (orderStatus is not ("sent" or "partially_received"))
                throw ProblemException.Conflict("invalid_status", $"O pedido {order.GetString("code")} está em {orderStatus} e não pode ser recebido.");
        }
        var orderItemSpec = OrderSpec.Children[0];
        var receiptItemSpec = ReceiptSpec.Children[0];
        var orderLines = order.Children[0].ToDictionary(row => row.Id!.Value);

        for (var i = 0; i < receipt.Children[0].Count; i++)
        {
            var rItem = receipt.Children[0][i];
            var orderItemId = rItem.Get(receiptItemSpec, "purchaseOrderItemId") as Guid?;
            if (orderItemId is null) continue;
            // Extra manual lines have no link. A supplied link must refer to the same product
            // on this order, otherwise stock and the remaining order balance diverge.
            if (!orderLines.TryGetValue(orderItemId.Value, out var target))
            {
                if (sign < 0) continue;
                throw ProblemException.Invalid($"items[{i}].purchaseOrderItemId", "Item não pertence ao pedido.");
            }
            if (sign > 0 && !Equals(target.Get(orderItemSpec, "productId"), rItem.Get(receiptItemSpec, "productId")))
                throw ProblemException.Invalid($"items[{i}].productId", "Produto diferente do item do pedido.");

            var ordered = (decimal)target.Get(orderItemSpec, "quantity")!;
            var current = (decimal)target.Get(orderItemSpec, "receivedQuantity")!;
            var delta = (decimal)rItem.Get(receiptItemSpec, "quantity")! * sign;
            var next = current + delta;
            if (sign > 0 && next > ordered)
                throw ProblemException.Invalid($"items[{i}].quantity", $"Recebimento maior que o saldo do pedido ({StockService.Scale(ordered - current, 4)}).");
            target.Set(orderItemSpec, "receivedQuantity", Math.Max(StockService.Scale(next, 4), 0m));
        }

        var allReceived = order.Children[0].All(o => (decimal)o.Get(orderItemSpec, "receivedQuantity")! >= (decimal)o.Get(orderItemSpec, "quantity")!);
        var anyReceived = order.Children[0].Any(o => (decimal)o.Get(orderItemSpec, "receivedQuantity")! > 0m);
        order.Set("status", allReceived ? "received" : anyReceived ? "partially_received" : "sent");

        await GenericCrudEngine.UpdateRecordAsync(tx, existingOrder, order, ct);
    }
}
