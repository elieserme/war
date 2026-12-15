// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class PurchaseReceiptItem : AuditedEntity
{
    public Guid ReceiptId { get; set; }
    public Guid? PurchaseOrderItemId { get; set; }
    public Guid ProductId { get; set; }
    public string Description { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal ApportionedCosts { get; set; }
    public decimal Total { get; set; }
    public bool UpdateSalePrice { get; set; }
    public decimal? NewSalePrice { get; set; }

    /// <summary>[{code, quantity, expirationDate, manufacturingDate}] of a tracked product (jsonb; 04 §6.3)</summary>
    public string Lots { get; set; } = "[]";
}
