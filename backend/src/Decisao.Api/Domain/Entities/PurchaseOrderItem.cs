// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class PurchaseOrderItem : AuditedEntity
{
    public Guid PurchaseOrderId { get; set; }
    public short Line { get; set; }
    public Guid ProductId { get; set; }
    public string Description { get; set; } = "";
    public string? SupplierSku { get; set; }
    public decimal Quantity { get; set; }
    public decimal ReceivedQuantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal Total { get; set; }
}
