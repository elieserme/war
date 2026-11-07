// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class InventoryCountItem : AuditedEntity
{
    public Guid InventoryCountId { get; set; }
    public Guid ProductId { get; set; }
    public decimal? ExpectedQuantity { get; set; }
    public decimal? CountedQuantity { get; set; }
    public Guid? CountedBy { get; set; }
    public DateTime? CountedAt { get; set; }
}
