// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class InventoryCount : AuditedEntity
{
    public long Number { get; set; }
    public string Code { get; set; } = "";
    public Guid WarehouseId { get; set; }
    public string Scope { get; set; } = "full";
    public Guid? CategoryId { get; set; }
    public string Status { get; set; } = "open";
    public DateTime? StartedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? Notes { get; set; }
    public List<InventoryCountItem> Items { get; set; } = [];
}
