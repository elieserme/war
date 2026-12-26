using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    private static async Task<IResult> ConfirmReceiptAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.confirm", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, ReceiptSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "confirmar");

        var receipt = existing.Clone();
        var warehouseId = receipt.GetGuid("warehouseId")!.Value;
        await StockService.RequireWarehouseAsync(tx, warehouseId, "warehouseId", ct);

        // Lock the order before stock in both confirmation and reversal. A later failure
        // rolls back the order balance with the inventory and the payable.
        var orderId = receipt.GetGuid("purchaseOrderId");
        if (orderId.HasValue)
            await UpdateOrderReceivedQuantitiesAsync(tx, caller, orderId.Value, receipt, +1, ct);

        await ReceiveStockAsync(tx, caller, receipt, warehouseId, id, ct);
        await CreatePayableAsync(tx, receipt, id, ct);

        receipt.Set("status", "confirmed");
        receipt.Set("receivedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, receipt, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, receipt, ctx.RequestServices).ToJsonString(), "application/json");
    }
}
