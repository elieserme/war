using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Purchases;
using Decisao.Api.Features.Stock;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.PurchaseReceipts;

/// <summary>
/// Receipts of goods (04 §7, §11.5): confirming one moves the stock in at the cost of each item
/// with its share of freight and other costs, updates the product costs (and the sale price
/// when asked), the received quantities of the order and makes the payable
/// </summary>
public sealed class PurchaseReceiptResource : CrudResource<PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>
{
    public const string EntityName = "PurchaseReceipt";

    public override string Route => "/v1/purchase-receipts";
    public override string Entity => EntityName;
    public override string Permission => "purchase_receipts";
    public override IReadOnlyList<string> Search => ["code", "invoiceNumber", "invoiceKey"];

    protected override IEnumerable<ResourceField<PurchaseReceipt>> ListFields =>
    [
        ResourceField<PurchaseReceipt>.Of("number", e => e.Number),
        ResourceField<PurchaseReceipt>.Of("code", e => e.Code),
        ResourceField<PurchaseReceipt>.Of("purchaseOrderId", e => e.PurchaseOrderId),
        ResourceField<PurchaseReceipt>.Of("supplierId", e => e.SupplierId),
        ResourceField<PurchaseReceipt>.Of("warehouseId", e => e.WarehouseId),
        ResourceField<PurchaseReceipt>.Of("status", e => e.Status),
        ResourceField<PurchaseReceipt>.Of("invoiceNumber", e => e.InvoiceNumber),
        ResourceField<PurchaseReceipt>.Of("invoiceSeries", e => e.InvoiceSeries),
        ResourceField<PurchaseReceipt>.Of("invoiceKey", e => e.InvoiceKey),
        ResourceField<PurchaseReceipt>.Of("invoiceDate", e => e.InvoiceDate),
        ResourceField<PurchaseReceipt>.Of("receivedAt", e => e.ReceivedAt),
        ResourceField<PurchaseReceipt>.Of("subtotal", e => e.Subtotal),
        ResourceField<PurchaseReceipt>.Of("discountAmount", e => e.DiscountAmount),
        ResourceField<PurchaseReceipt>.Of("freightAmount", e => e.FreightAmount),
        ResourceField<PurchaseReceipt>.Of("otherCosts", e => e.OtherCosts),
        ResourceField<PurchaseReceipt>.Of("total", e => e.Total),
        ResourceField<PurchaseReceipt>.Of("generatePayable", e => e.GeneratePayable),
        ResourceField<PurchaseReceipt>.Of("paymentTermId", e => e.PaymentTermId),
        ResourceField<PurchaseReceipt>.Of("financialCategoryId", e => e.FinancialCategoryId),
        ResourceField<PurchaseReceipt>.Of("notes", e => e.Notes),
    ];

    public override IQueryable<PurchaseReceipt> Query(AppDbContext db) => db.PurchaseReceipts.Include(r => r.Items.OrderBy(i => i.Id));

    public override async Task Load(Sql sql, IReadOnlyList<PurchaseReceipt> records, CancellationToken ct)
    {
        await sql.Children(records, e => e.Items, nameof(PurchaseReceiptItem.ReceiptId), c => c.ReceiptId, "t.id", ct);
    }

    public override async Task SaveChildren(Sql sql, PurchaseReceipt record, PurchaseReceipt? stored, CancellationToken ct)
    {
        await sql.SaveChildren(stored?.Items, record.Items, c => c.ReceiptId = record.Id, ct);
    }


    public static PurchaseReceiptResponse Snap(PurchaseReceipt e) => new(e.Id, e.Number, e.Code, e.PurchaseOrderId, e.SupplierId,
        e.WarehouseId, e.Status, e.InvoiceNumber, e.InvoiceSeries, e.InvoiceKey, e.InvoiceDate, e.ReceivedAt, e.Subtotal, e.DiscountAmount,
        e.FreightAmount, e.OtherCosts, e.Total, e.GeneratePayable, e.PaymentTermId, e.FinancialCategoryId, e.Notes,
        e.Items.OrderBy(i => i.Id).Select(i => new PurchaseReceiptItemResponse(i.Id, i.PurchaseOrderItemId, i.ProductId, i.Description,
            i.Quantity, i.UnitCost, i.DiscountAmount, i.ApportionedCosts, i.Total, i.UpdateSalePrice, i.NewSalePrice,
            Lots.Views(i.Lots))).ToList());

    public override PurchaseReceiptResponse ToResponse(PurchaseReceipt e) => Snap(e);

    public override PurchaseReceiptRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<PurchaseReceiptRequest>())!;
        request.RestoredNumber = (long?)data["number"];
        request.RestoredCode = (string?)data["code"];
        return request;
    }

    public override void Apply(PurchaseReceiptRequest r, PurchaseReceipt e, CrudContext context)
    {
        e.PurchaseOrderId = r.PurchaseOrderId;
        e.SupplierId = r.SupplierId!.Value;
        e.WarehouseId = r.WarehouseId!.Value;
        e.InvoiceNumber = r.InvoiceNumber;
        e.InvoiceSeries = r.InvoiceSeries;
        e.InvoiceKey = r.InvoiceKey;
        e.InvoiceDate = r.InvoiceDate;
        e.FreightAmount = PurchaseRules.Round(r.FreightAmount!.Value);
        e.OtherCosts = PurchaseRules.Round(r.OtherCosts!.Value);
        e.GeneratePayable = r.GeneratePayable!.Value;
        e.PaymentTermId = r.PaymentTermId;
        e.FinancialCategoryId = r.FinancialCategoryId;
        e.Notes = r.Notes;
        Children.Replace(e.Items, r.Items, (row, i) =>
        {
            i.PurchaseOrderItemId = row.PurchaseOrderItemId;
            i.ProductId = row.ProductId!.Value;
            i.Description = row.Description ?? "";
            i.Quantity = PurchaseRules.Round(row.Quantity!.Value, 4);
            i.UnitCost = PurchaseRules.Round(row.UnitCost!.Value, 4);
            i.DiscountAmount = PurchaseRules.Round(row.DiscountAmount!.Value);
            i.UpdateSalePrice = row.UpdateSalePrice!.Value;
            i.NewSalePrice = row.NewSalePrice is { } price ? PurchaseRules.Round(price) : null;
            i.Lots = Lots.Raw(row.Lots);
        });
    }

    /// <summary>The totals of a receipt, with the share of freight and other costs of each item</summary>
    public static void Totals(PurchaseReceipt receipt)
    {
        var items = receipt.Items;
        (receipt.Subtotal, receipt.DiscountAmount, receipt.Total) =
            PurchaseRules.Totals(items.Select(i => new ReceiptItem(i)).ToList(), receipt.FreightAmount, receipt.OtherCosts);
        var shares = PurchaseRules.Apportion(receipt.FreightAmount + receipt.OtherCosts, items.Select(i => i.Total).ToList(),
            items.Select(i => i.Quantity).ToList());
        for (var i = 0; i < items.Count; i++)
        {
            items[i].ApportionedCosts = PurchaseRules.Round(shares[i]);
        }
    }

    public override async Task Validate(CrudContext context, PurchaseReceiptRequest request, PurchaseReceipt record,
        PurchaseReceipt? existing)
    {
        var db = context.Db;
        if (existing is not null)
        {
            DocumentNumbers.RequireEditable(existing.Status, "draft");
        }
        else
        {
            (record.Number, record.Code) = request is { RestoredNumber: { } n, RestoredCode: { } c }
                ? (n, c)
                : await DocumentNumbers.Next(db, "purchase_receipt");
            record.Status = "draft";
            record.ReceivedAt = null;
        }
        await PurchaseRules.RequireSupplier(db, record.SupplierId);
        await context.Services.GetRequiredService<StockService>().RequireWarehouse(record.WarehouseId, "warehouseId");
        await PurchaseRules.RequireTerm(db, record.PaymentTermId);
        if (record.FinancialCategoryId is { } category
            && (await db.Sql.Find<FinancialCategory>(category))?.Kind != "expense")
        {
            throw Problem.Invalid("financialCategoryId", "Informe uma categoria de despesa.").ToException();
        }
        PurchaseOrder? order = null;
        if (record.PurchaseOrderId is { } orderId)
        {
            order = await db.Sql.Find<PurchaseOrder>(orderId)
                ?? throw Problem.Invalid("purchaseOrderId", "Pedido de compra não encontrado.").ToException();
            await db.Sql.Children([order], o => o.Items, nameof(PurchaseOrderItem.PurchaseOrderId), c => c.PurchaseOrderId, "t.line, t.id");
            if (order.SupplierId != record.SupplierId)
            {
                throw Problem.Invalid("supplierId", "O fornecedor deve ser o do pedido.").ToException();
            }
        }
        for (var i = 0; i < record.Items.Count; i++)
        {
            var item = record.Items[i];
            var name = await PurchaseRules.ProductName(db, item.ProductId, i);
            if (string.IsNullOrWhiteSpace(item.Description))
            {
                item.Description = name;
            }
            if (item.PurchaseOrderItemId is { } orderItem
                && order?.Items.Any(o => o.Id == orderItem && o.ProductId == item.ProductId) != true)
            {
                throw Problem.Invalid($"items[{i}].purchaseOrderItemId", "Item do pedido não encontrado para este produto.").ToException();
            }
            if (item is { UpdateSalePrice: true, NewSalePrice: null })
            {
                throw Problem.Invalid($"items[{i}].newSalePrice", "Informe o novo preço de venda.").ToException();
            }
        }
        // The lots may still be missing in a draft: confirming requires them
        await context.Services.GetRequiredService<StockService>().CheckItemLots(record.Items, i => i.ProductId, i => i.Quantity,
            i => i.Lots, (i, lots) => i.Lots = lots, false);
        Totals(record);
    }

    public override Task BeforeDelete(CrudContext context, PurchaseReceipt record)
    {
        DocumentNumbers.RequireEditable(record.Status, "draft");
        return Task.CompletedTask;
    }

    private sealed class ReceiptItem(PurchaseReceiptItem item) : PurchaseRules.IItem
    {
        public decimal Quantity => item.Quantity;
        public decimal UnitCost => item.UnitCost;
        public decimal DiscountAmount => item.DiscountAmount;
        public decimal Total { set => item.Total = value; }
    }
}
