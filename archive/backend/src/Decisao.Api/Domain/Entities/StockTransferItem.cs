// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class StockTransferItem : AuditedEntity
{
    public Guid TransferId { get; set; }
    public Guid ProductId { get; set; }
    public decimal Quantity { get; set; }

    /// <summary>[{code, quantity, expirationDate, manufacturingDate}] of a tracked product (jsonb; 04 §6.3)</summary>
    public string Lots { get; set; } = "[]";
}
