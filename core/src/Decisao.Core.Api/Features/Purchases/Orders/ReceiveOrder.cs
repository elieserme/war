using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    private static async Task<IResult> CreateReceiptFromOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.create", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var order = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        caller.RequireStoreAccess(order.GetGuid("storeId"));
        var status = order.GetString("status") ?? string.Empty;
        if (status is not ("sent" or "partially_received"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "receber");

        // Later partial receipts must not charge the order's freight and other costs again.
        var check = tx.Sql("""
            select exists (
                select 1 from active_purchase_receipt
                where tenant_id = $1 and company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and purchase_order_id = $3 and status = 'confirmed')
            """);
        var hasConfirmed = (bool)(await check.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, id], ct))!;

        var orderItemSpec = OrderSpec.Children[0];
        var receiptItemSpec = ReceiptSpec.Children[0];
        var receipt = new CrudRecord(ReceiptSpec);
        receipt.Set("purchaseOrderId", id);
        receipt.Set("supplierId", order.GetGuid("supplierId"));
        receipt.Set("warehouseId", order.GetGuid("warehouseId"));
        receipt.Set("paymentTermId", order.GetGuid("paymentTermId"));
        receipt.Set("freightAmount", hasConfirmed ? 0m : order.GetDecimal("freightAmount"));
        receipt.Set("otherCosts", hasConfirmed ? 0m : order.GetDecimal("otherCosts"));
        receipt.Set("generatePayable", true);

        foreach (var item in order.Children[0])
        {
            var qty = (decimal)item.Get(orderItemSpec, "quantity")!;
            var rec = (decimal)item.Get(orderItemSpec, "receivedQuantity")!;
            var remaining = StockService.Scale(qty - rec, 4);
            if (remaining <= 0m) continue;

            var itemDisc = (decimal)(item.Get(orderItemSpec, "discountAmount") ?? 0m);
            var propDisc = qty > 0m ? FinanceLedgerService.Scale2(itemDisc * remaining / qty) : 0m;

            var row = new ChildRow(receiptItemSpec.Fields.Count);
            row.Set(receiptItemSpec, "purchaseOrderItemId", item.Id);
            row.Set(receiptItemSpec, "productId", item.Get(orderItemSpec, "productId"));
            row.Set(receiptItemSpec, "description", item.Get(orderItemSpec, "description"));
            row.Set(receiptItemSpec, "quantity", remaining);
            row.Set(receiptItemSpec, "unitCost", item.Get(orderItemSpec, "unitCost"));
            row.Set(receiptItemSpec, "discountAmount", propDisc);
            row.Set(receiptItemSpec, "apportionedCosts", 0m);
            row.Set(receiptItemSpec, "updateSalePrice", false);
            row.Set(receiptItemSpec, "lots", "[]");
            receipt.Children[0].Add(row);
        }

        if (receipt.Children[0].Count == 0)
            throw ProblemException.Conflict("nothing_to_receive", "Todos os itens do pedido já foram recebidos.");

        await ReceiptSpec.Hooks.ValidateAsync(tx, caller, receipt, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, receipt, ct);
        await tx.CommitAsync(ct);

        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/purchase-receipts/{receipt.Id!.Value}";
        ctx.Response.Headers.Location = location;
        return GenericCrudEngine.WriteRecordResult(caller, receipt, ctx.RequestServices, StatusCodes.Status201Created);
    }
}
