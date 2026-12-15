// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class ServiceOrderItem : AuditedEntity
{
    public Guid ServiceOrderId { get; set; }
    public short Line { get; set; }
    public string Kind { get; set; } = "";
    public Guid ProductId { get; set; }
    public string Description { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal Total { get; set; }
    public decimal UnitCost { get; set; }
    public Guid? TechnicianId { get; set; }
    public bool StockApplied { get; set; }

    /// <summary>The service code of the product when the item was written (a service), for the NFS-e</summary>
    public string? ServiceCode { get; set; }

    /// <summary>[{code, quantity, expirationDate, manufacturingDate}] of a tracked product (jsonb; 04 §6.3)</summary>
    public string Lots { get; set; } = "[]";
}
