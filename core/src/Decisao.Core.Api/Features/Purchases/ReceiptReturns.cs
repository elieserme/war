using System.ComponentModel.DataAnnotations;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record ReceiptPortion(Guid LineId, decimal Quantity, decimal? ExpectedReturned,
    [property: Required, StringLength(1000)] string Reason);

internal static class ReceiptReturns
{
    // Measures represent the entire line. Cumulative rounding prevents a negative last
    // allocation on receipts with many small lines, and reconciles to the original cents.
    internal static decimal[] Allocate(CrudRecord receipt, decimal extra, decimal[] totals, decimal[] quantities)
    {
        var spec = PurchasesEndpoints.ReceiptSpec.Children[0];
        var rows = receipt.Children[0];
        var weight = rows.Any(r => r.Get(spec, "weightKg") != null);
        var volume = rows.Any(r => r.Get(spec, "volumeLiters") != null);
        if (!weight && !volume) return PurchasesEndpoints.Apportion(extra, totals, quantities);
        var key = weight ? "weightKg" : "volumeLiters";
        var measures = rows.Select(r => r.Get(spec, key) as decimal? ?? 0m).ToArray();
        if ((weight && volume) || measures.Any(n => n is <= 0 or > 99999999 || StockService.Scale(n, 4) != n))
            throw ProblemException.Invalid("items", "Informe apenas peso ou apenas volume positivo em todos os itens.");
        var sum = measures.Sum();
        decimal accumulated = 0, previous = 0;
        for (int i = 0; i < measures.Length; i++)
        {
            accumulated += measures[i];
            var current = FinanceLedgerService.Scale2(extra * (accumulated / sum));
            measures[i] = current - previous;
            previous = current;
        }
        return measures;
    }

    // Lock before comparing the client's balance. A retry after a lost response
    // cannot post a second movement or another credit against the same quantity.
    internal static async Task<IResult> PostAsync(HttpContext ctx, Guid id, ReceiptPortion body, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.confirm", ct);
        if (string.IsNullOrWhiteSpace(body.Reason) || body.Reason.Length > 1000)
            throw ProblemException.Invalid("reason", "Informe o motivo da devolução.");
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var spec = PurchasesEndpoints.ReceiptSpec;
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, id, true, ct)
            ?? throw ProblemException.NotFound();
        var receipt = existing.Clone();
        var child = spec.Children[0];
        var rows = receipt.Children[0];
        if (receipt.GetString("status") is not ("confirmed" or "partially_returned")
            || receipt.Get("invoiceDate") != null || receipt.GetString("invoiceNumber") is { Length: > 0 }
            || receipt.GetString("invoiceSeries") is { Length: > 0 } || receipt.GetString("invoiceKey") is { Length: > 0 }
            || (receipt.GetDecimal("freightAmount") > 0 && receipt.GetDecimal("otherCosts") > 0)
            || rows.Any(r => StockService.ItemLots(child, r).Count > 0))
            throw ProblemException.Conflict("invalid_status", "Recebimento não elegível para devolução manual.");
        var row = rows.SingleOrDefault(r => r.Id == body.LineId)
            ?? throw ProblemException.Invalid("lineId", "Item não encontrado neste recebimento.");
        var before = (decimal)row.Get(child, "returnedQuantity")!;
        if (body.ExpectedReturned != before)
            throw ProblemException.Conflict("stale_return", "Saldo alterado. Atualize o recebimento.");
        var quantity = (decimal)row.Get(child, "quantity")!;
        var qty = body.Quantity;
        if (qty <= 0 || qty > quantity - before || StockService.Scale(qty, 4) != qty)
            throw ProblemException.Invalid("quantity", "Quantidade inválida ou superior ao saldo.");
        var total = (decimal)row.Get(child, "total")!;
        var costs = (decimal)row.Get(child, "apportionedCosts")!;
        // Return the rounding residual on the final fraction, separately for goods and expenses.
        decimal Portion(decimal value) => FinanceLedgerService.Scale2(value * (before + qty) / quantity)
            - FinanceLedgerService.Scale2(value * before / quantity);
        var warehouse = receipt.GetGuid("warehouseId")!.Value;
        await StockService.RequireWarehouseAsync(tx, warehouse, "warehouseId", ct);
        await StockService.MoveLinesAsync(tx, warehouse, StockService.DirectionOut,
            new StockMoveSource("reversal", "purchase_return", id),
            [new StockLine((Guid)row.Get(child, "productId")!, qty, StockService.Scale((total + costs) / quantity, 4),
                $"{body.LineId}: {body.Reason.Trim()}")], allowNegative: false, ct);
        if (receipt.GetBool("generatePayable") && Portion(total) + Portion(costs) > 0)
            await FinanceEndpoints.CreditPurchaseAsync(tx, receipt, Portion(total) + Portion(costs), ct);
        row.Set(child, "returnedQuantity", before + qty);
        receipt.Set("status", rows.All(r => Equals(r.Get(child, "returnedQuantity"), r.Get(child, "quantity")))
            ? "returned" : "partially_returned");
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, receipt, ct);
        await tx.CommitAsync(ct);
        return Results.Text(GenericCrudEngine.PresentRecord(caller, receipt, ctx.RequestServices).ToJsonString(), "application/json");
    }
}
