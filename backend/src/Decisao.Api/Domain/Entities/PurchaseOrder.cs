// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class PurchaseOrder : AuditedEntity
{
    public long Number { get; set; }
    public string Code { get; set; } = "";
    public Guid SupplierId { get; set; }
    public Guid StoreId { get; set; }
    public Guid WarehouseId { get; set; }
    public string Status { get; set; } = "draft";
    public DateOnly IssueDate { get; set; }
    public DateOnly? ExpectedDate { get; set; }
    public Guid? PaymentTermId { get; set; }
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal FreightAmount { get; set; }
    public decimal OtherCosts { get; set; }
    public decimal Total { get; set; }
    public string? Notes { get; set; }
    public string? InternalNotes { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    public List<PurchaseOrderItem> Items { get; set; } = [];
}
