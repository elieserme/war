using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    public static readonly ResourceSpec ReceiptSpec = new()
    {
        Entity = "PurchaseReceipt",
        Table = "purchase_receipt",
        Permission = "purchase_receipts",
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("purchaseOrderId", "purchase_order_id", ColumnKind.Uuid),
            new("supplierId", "supplier_id", ColumnKind.Uuid, Required: true),
            new("warehouseId", "warehouse_id", ColumnKind.Uuid, Required: true),
            new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "draft"),
            new("invoiceNumber", "invoice_number", ColumnKind.Text, MaxLength: 20),
            new("invoiceSeries", "invoice_series", ColumnKind.Text, MaxLength: 5),
            new("invoiceKey", "invoice_key", ColumnKind.Text, Pattern: "[0-9]{44}", PatternMessage: "A chave de acesso tem 44 dígitos.", Transform: DigitsOrNull),
            new("invoiceDate", "invoice_date", ColumnKind.Date),
            new("receivedAt", "received_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("subtotal", "subtotal", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("discountAmount", "discount_amount", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("freightAmount", "freight_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("otherCosts", "other_costs", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
            new("generatePayable", "generate_payable", ColumnKind.Bool, DefaultValue: true),
            new("paymentTermId", "payment_term_id", ColumnKind.Uuid),
            new("financialCategoryId", "financial_category_id", ColumnKind.Uuid),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
        ],
        Children =
        [
            new("items", "purchase_receipt_item", "receipt_id", "position, id",
            [
                new("position", "position", ColumnKind.SmallInt, Mode: FieldMode.Hidden, DefaultValue: (short)0),
                new("purchaseOrderItemId", "purchase_order_item_id", ColumnKind.Uuid),
                new("productId", "product_id", ColumnKind.Uuid, Required: true),
                new("description", "description", ColumnKind.Text, MaxLength: 255),
                new("quantity", "quantity", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0.0001m),
                new("unitCost", "unit_cost", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0m),
                new("discountAmount", "discount_amount", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
                new("weightKg", "weight_kg", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0.0001m),
                new("volumeLiters", "volume_liters", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0.0001m),
                new("returnedQuantity", "returned_quantity", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("apportionedCosts", "apportioned_costs", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("total", "total", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 2, DefaultValue: 0m),
                new("updateSalePrice", "update_sale_price", ColumnKind.Bool, DefaultValue: false),
                new("newSalePrice", "new_sale_price", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
                new("lots", "lots", ColumnKind.Json, DefaultValue: "[]"),
            ])
        ],
        SearchJsonFields = ["code", "invoiceNumber", "invoiceKey"],
        Hooks = new PurchaseReceiptHooks()
    };

    private static string? DigitsOrNull(string s)
    {
        var d = DocumentValidator.DigitsOnly(s);
        return d.Length == 0 ? null : d;
    }

    private sealed class PurchaseReceiptHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
                GenericCrudEngine.RequireEditableStatus(existing, "draft");
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("purchase_receipt", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "draft");
            }

            await RequireActiveSupplierAsync(tx, record.GetGuid("supplierId"), ct);
            await StockService.RequireWarehouseAsync(tx, record.GetGuid("warehouseId"), "warehouseId", ct);
            await ComputeTotalsAndNamesAsync(tx, caller, record, ReceiptSpec.Children[0], "position", ct);

            var itemSpec = ReceiptSpec.Children[0];
            foreach (var row in record.Children[0]) row.Set(itemSpec, "returnedQuantity", 0m);
            AllocateReceiptCosts(record);

            await StockService.CheckItemLotsAsync(tx, record, 0, required: false, ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "draft");
            return Task.CompletedTask;
        }
    }
}
