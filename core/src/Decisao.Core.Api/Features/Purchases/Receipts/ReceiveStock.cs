using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    private static async Task ReceiveStockAsync(
        DbWriteTx tx, CallerContext caller, CrudRecord receipt, Guid warehouseId, Guid id, CancellationToken ct)
    {
        var products = await StockService.CheckItemLotsAsync(tx, receipt, 0, required: true, ct);
        AllocateReceiptCosts(receipt);
        var itemSpec = ReceiptSpec.Children[0];
        var lines = new List<StockLine>(receipt.Children[0].Count);
        var prices = new PgWriteBatch(tx);
        var notes = $"Recebimento {receipt.GetString("code")}";

        // Keep document order for repeated products. A later cost-only line must not
        // undo a sale price explicitly set on an earlier line.
        foreach (var row in receipt.Children[0])
        {
            var productId = (Guid)row.Get(itemSpec, "productId")!;
            var quantity = (decimal)row.Get(itemSpec, "quantity")!;
            var total = (decimal)row.Get(itemSpec, "total")! + (decimal)row.Get(itemSpec, "apportionedCosts")!;
            var cost = StockService.Scale(total / quantity, 4);
            lines.Add(new StockLine(productId, quantity, cost, notes, StockService.ItemLots(itemSpec, row)));

            if (row.Get(itemSpec, "updateSalePrice") is true && row.Get(itemSpec, "newSalePrice") is decimal salePrice)
                prices.Add("""
                    update active_product set cost_price = $1, updated_at = $2, updated_by = $3, sale_price = $7
                    where tenant_id = $4 and company_uuid = $5 and id = $6
                      and exists (select 1 from public.company where tenant_id = $4 and company_uuid = $5 and deleted_at is null)
                    """, [cost, tx.Now, caller.UserId, caller.TenantId, caller.CompanyUuid, productId, salePrice]);
            else
                prices.Add("""
                    update active_product set cost_price = $1, updated_at = $2, updated_by = $3
                    where tenant_id = $4 and company_uuid = $5 and id = $6
                      and exists (select 1 from public.company where tenant_id = $4 and company_uuid = $5 and deleted_at is null)
                    """, [cost, tx.Now, caller.UserId, caller.TenantId, caller.CompanyUuid, productId]);
        }

        await StockService.MoveLinesAsync(
            tx, warehouseId, StockService.DirectionIn,
            new StockMoveSource("purchase", "purchase_receipt", id), lines, allowNegative: false, ct, validatedProducts: products);
        await prices.ExecuteAsync(ct);
    }
}
