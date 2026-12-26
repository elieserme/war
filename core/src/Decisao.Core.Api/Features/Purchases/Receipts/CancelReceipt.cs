using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    private static async Task<IResult> CancelReceiptAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.confirm", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, ReceiptSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var receipt = existing.Clone();
        var status = receipt.GetString("status") ?? string.Empty;
        if (status == "confirmed")
        {
            var orderId = receipt.GetGuid("purchaseOrderId");
            if (orderId.HasValue)
                await UpdateOrderReceivedQuantitiesAsync(tx, caller, orderId.Value, receipt, -1, ct);

            var itemSpec = ReceiptSpec.Children[0];
            var notes = $"Cancelamento de {receipt.GetString("code")}";
            var lines = receipt.Children[0]
                .Select(r => new StockLine(
                    (Guid)r.Get(itemSpec, "productId")!,
                    (decimal)r.Get(itemSpec, "quantity")!,
                    Notes: notes,
                    Lots: StockService.ItemLots(itemSpec, r)))
                .ToArray();

            await StockService.MoveLinesAsync(
                tx, receipt.GetGuid("warehouseId")!.Value, StockService.DirectionOut,
                new StockMoveSource("reversal", "purchase_receipt", id), lines, allowNegative: false, ct);

            await FinanceLedgerService.CancelTitlesBySourceAsync(tx, "purchase_receipt", id, notes, ct);
        }
        else if (status != "draft")
        {
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");
        }

        receipt.Set("status", "cancelled");
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, receipt, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, receipt, ctx.RequestServices).ToJsonString(), "application/json");
    }
}
