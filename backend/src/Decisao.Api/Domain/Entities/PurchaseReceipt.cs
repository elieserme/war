// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class PurchaseReceipt : AuditedEntity
{
    public long Number { get; set; }
    public string Code { get; set; } = "";
    public Guid? PurchaseOrderId { get; set; }
    public Guid SupplierId { get; set; }
    public Guid WarehouseId { get; set; }
    public string Status { get; set; } = "draft";
    public string? InvoiceNumber { get; set; }
    public string? InvoiceSeries { get; set; }
    public string? InvoiceKey { get; set; }
    public DateOnly? InvoiceDate { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal FreightAmount { get; set; }
    public decimal OtherCosts { get; set; }
    public decimal Total { get; set; }
    public bool GeneratePayable { get; set; } = true;
    public Guid? PaymentTermId { get; set; }
    public Guid? FinancialCategoryId { get; set; }
    public string? Notes { get; set; }
    public List<PurchaseReceiptItem> Items { get; set; } = [];
}
