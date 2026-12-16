using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.PaymentTerms;
using Decisao.Api.Features.Products;
using Decisao.Api.Features.PurchaseOrders;
using Decisao.Api.Features.PurchaseReceipts;
using Decisao.Api.Features.Stock;
using Decisao.Api.Infrastructure.Persistence;
using System.Text.Json.Nodes;

namespace Decisao.Api.Features.Purchases;

/// <summary>What a receipt does to the order, the products, the stock and the payables when it is confirmed or cancelled</summary>
public sealed class PurchaseFlows(AppDbContext db, AuditTrail trail, StockService stock, Ledger ledger)
{
    /// <summary>The order of the receipt, locked and tracked, with its snapshot as it was; null without an order</summary>
    private async Task<(PurchaseOrder Order, string Before)?> LockOrder(PurchaseReceipt receipt)
    {
        if (receipt.PurchaseOrderId is not { } id)
        {
            return null;
        }
        await Locks.Row(db, "purchase_order", id);
        var order = (await Crud.Read(new PurchaseOrderResource(), db.Sql, db.Sql.From<PurchaseOrder>($"t.id = {id}"), default)).FirstOrDefault();
        return order is null ? null : (order, Crud.Json(PurchaseOrderResource.Snap(order)));
    }

    private async Task WriteOrder(PurchaseOrder order, string before)
    {
        var snapshot = PurchaseOrderResource.Snap(order);
        if (Crud.Json(snapshot) != before)
        {
            trail.Record(PurchaseOrderResource.EntityName, order.Id, RevType.Update, snapshot);
        }
        await db.Sql.Update(order);
        await db.Sql.UpdateMany(order.Items);
    }

    /// <summary>Adds (sign 1) or takes back (sign −1) the received quantities of the order and updates its status</summary>
    private static void ReceiveQuantities(PurchaseOrder order, PurchaseReceipt receipt, int sign)
    {
        var rows = receipt.Items.OrderBy(i => i.Id).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].PurchaseOrderItemId is not { } orderItem || order.Items.FirstOrDefault(o => o.Id == orderItem) is not { } item)
            {
                continue;
            }
            var next = item.ReceivedQuantity + rows[i].Quantity * sign;
            if (next > item.Quantity)
            {
                throw Problem.Invalid($"items[{i}].quantity",
                    $"Recebimento maior que o saldo do pedido ({Ledger.Plain(item.Quantity - item.ReceivedQuantity)}).").ToException();
            }
            item.ReceivedQuantity = PurchaseRules.Round(Math.Max(next, 0), 4);
        }
        order.Status = order.Items.All(i => i.ReceivedQuantity >= i.Quantity) ? "received"
            : order.Items.Any(i => i.ReceivedQuantity > 0) ? "partially_received" : "sent";
    }

    /// <summary>Changes the product through its record, so it keeps its history</summary>
    private async Task ChangeProduct(Guid id, Action<Product> change)
    {
        await Locks.Row(db, "product", id);
        var product = await db.Sql.Find<Product>(id);
        if (product is null)
        {
            return;
        }
        var before = Crud.Json(ProductResource.Snap(product));
        change(product);
        var snapshot = ProductResource.Snap(product);
        if (Crud.Json(snapshot) != before)
        {
            trail.Record("Product", id, RevType.Update, snapshot);
            await db.Sql.Update(product);
        }
    }

    /// <summary>draft → confirmed: the order, the costs, the stock and the payable</summary>
    public async Task Confirm(PurchaseReceipt receipt)
    {
        if (receipt.Status != "draft")
        {
            throw Common.Documents.DocumentNumbers.InvalidStatus(receipt.Status, "confirmar");
        }
        var locked = await LockOrder(receipt);
        if (locked is { Order: var order } && order.Status is not ("sent" or "partially_received"))
        {
            throw Problem.Conflict("invalid_status", $"O pedido {order.Code} está em {order.Status} e não pode ser recebido.").ToException();
        }
        await stock.RequireWarehouse(receipt.WarehouseId, "warehouseId");
        PurchaseReceiptResource.Totals(receipt);
        if (locked is { } o)
        {
            ReceiveQuantities(o.Order, receipt, 1);
            await WriteOrder(o.Order, o.Before);
        }
        var lines = new List<StockLine>();
        foreach (var row in receipt.Items.OrderBy(i => i.Id))
        {
            var cost = PurchaseRules.EntryCost(row.Total, row.ApportionedCosts, row.Quantity);
            lines.Add(new StockLine(row.ProductId, row.Quantity, cost, null, Lots.Stored(row.Lots)));
            await ChangeProduct(row.ProductId, p =>
            {
                p.CostPrice = cost;
                if (row.UpdateSalePrice && row.NewSalePrice is { } price)
                {
                    p.SalePrice = price;
                }
            });
        }
        await stock.MoveLines(receipt.WarehouseId, StockService.In, StockSource.Of("purchase", "purchase_receipt", receipt.Id), lines, false);
        if (receipt.GeneratePayable)
        {
            await Payable(receipt);
        }
        receipt.Status = "confirmed";
        receipt.ReceivedAt = Clock.Now();
    }

    /// <summary>The payable of the receipt (04 §11.5): installments by the term from the invoice date (or today)</summary>
    private async Task Payable(PurchaseReceipt receipt)
    {
        var category = receipt.FinancialCategoryId ?? await ledger.CategoryByCode(Ledger.PurchasesCategory)
            ?? throw Problem.Invalid("financialCategoryId", "Informe a categoria da conta a pagar.").ToException();
        if (receipt.Total <= 0)
        {
            return;
        }
        var start = receipt.InvoiceDate ?? Clock.Today();
        List<Due> dues = [new Due(start, receipt.Total)];
        if (receipt.PaymentTermId is { } term
            && (await db.Sql.Find<PaymentTerm>(term))?.Installments is { } installments)
        {
            dues = Ledger.Split(receipt.Total, TermInstallment.Of(JsonNode.Parse(installments) as JsonArray), start);
        }
        var description = receipt.InvoiceNumber is { } number ? $"Compra {receipt.Code} (NF {number})" : "Compra " + receipt.Code;
        var store = (await db.Sql.Find<Warehouse>(receipt.WarehouseId))?.StoreId;
        await ledger.CreateTitle(new NewTitle("payable", receipt.SupplierId, description, category, store, "purchase_receipt", receipt.Id,
            dues, null, receipt.InvoiceNumber));
    }

    /// <summary>A confirmed receipt takes its goods back out (409 insufficient_stock when they were used) and cancels its payable</summary>
    public async Task Cancel(PurchaseReceipt receipt)
    {
        switch (receipt.Status)
        {
            case "confirmed":
                if (await LockOrder(receipt) is { } o)
                {
                    ReceiveQuantities(o.Order, receipt, -1);
                    await WriteOrder(o.Order, o.Before);
                }
                var notes = "Cancelamento de " + receipt.Code;
                // Exits take the current average cost (04 §11.2)
                var lines = receipt.Items.OrderBy(i => i.Id)
                    .Select(i => new StockLine(i.ProductId, i.Quantity, null, notes, Lots.Stored(i.Lots))).ToList();
                await stock.MoveLines(receipt.WarehouseId, StockService.Out,
                    StockSource.Of("reversal", "purchase_receipt", receipt.Id) with { LotsOptional = true }, lines, false);
                // The payable goes with it, unless something was paid (reverse it first)
                var titles = (await db.Sql.List<FinancialTitle>($"t.source_type = 'purchase_receipt' and t.source_id = {receipt.Id}", "t.id"))
                    .Select(t => t.Id).ToList();
                foreach (var id in titles)
                {
                    var title = await ledger.LockTitle(id);
                    if (title is null)
                    {
                        continue;
                    }
                    var before = Crud.Json(FinancialTitles.FinancialTitleResource.Snap(title));
                    Ledger.Cancel(title, notes, Clock.Now());
                    await ledger.Write(new LockedTitle(title, 0, before));
                }
                break;
            case "draft":
                break;
            default:
                throw Common.Documents.DocumentNumbers.InvalidStatus(receipt.Status, "cancelar");
        }
        receipt.Status = "cancelled";
    }

    /// <summary>A draft receipt of what the order still has to receive; the freight and other costs come with the first receipt</summary>
    public async Task<PurchaseReceipt> Receive(PurchaseOrder order)
    {
        if (order.Status is not ("sent" or "partially_received"))
        {
            throw Common.Documents.DocumentNumbers.InvalidStatus(order.Status, "receber");
        }
        var confirmed = await db.Sql.Exists<PurchaseReceipt>($"t.purchase_order_id = {order.Id} and t.status = 'confirmed'");
        var (number, code) = await Common.Documents.DocumentNumbers.Next(db, "purchase_receipt");
        var receipt = new PurchaseReceipt
        {
            Id = Ids.New(), Number = number, Code = code, PurchaseOrderId = order.Id, SupplierId = order.SupplierId,
            WarehouseId = order.WarehouseId, PaymentTermId = order.PaymentTermId, Status = "draft", GeneratePayable = true,
            FreightAmount = confirmed ? 0.00m : order.FreightAmount, OtherCosts = confirmed ? 0.00m : order.OtherCosts,
        };
        foreach (var item in order.Items.OrderBy(i => i.Line).ThenBy(i => i.Id))
        {
            var left = item.Quantity - item.ReceivedQuantity;
            if (left <= 0)
            {
                continue;
            }
            receipt.Items.Add(new PurchaseReceiptItem
            {
                Id = Ids.New(), PurchaseOrderItemId = item.Id, ProductId = item.ProductId, Description = item.Description,
                UnitCost = item.UnitCost, Quantity = PurchaseRules.Round(left, 4),
                // The discount of the order item, in proportion to what is left
                DiscountAmount = PurchaseRules.Round(item.DiscountAmount * left / item.Quantity),
            });
        }
        PurchaseReceiptResource.Totals(receipt);
        await db.Sql.Insert(receipt);
        await db.Sql.InsertMany(receipt.Items.Select(i => { i.ReceiptId = receipt.Id; return i; }).ToList());
        trail.Record(PurchaseReceiptResource.EntityName, receipt.Id, RevType.Create, PurchaseReceiptResource.Snap(receipt));
        return receipt;
    }
}
