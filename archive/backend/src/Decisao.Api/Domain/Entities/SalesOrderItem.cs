// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class SalesOrderItem : AuditedEntity
{
    public Guid SalesOrderId { get; set; }
    public short Line { get; set; }
    public Guid ProductId { get; set; }
    public string Description { get; set; } = "";
    public string? UnitCode { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal ApportionedDiscount { get; set; }
    public decimal Total { get; set; }
    public decimal UnitCost { get; set; }
    public decimal CommissionPercent { get; set; }
    public string? Notes { get; set; }

    /// <summary>[{code, quantity, expirationDate, manufacturingDate}] of a tracked product (jsonb; 04 §6.3)</summary>
    public string Lots { get; set; } = "[]";
}
