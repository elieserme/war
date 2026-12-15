// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class StockTransfer : AuditedEntity
{
    public long Number { get; set; }
    public string Code { get; set; } = "";
    public Guid FromWarehouseId { get; set; }
    public Guid ToWarehouseId { get; set; }
    public string Status { get; set; } = "draft";
    public DateTime? CompletedAt { get; set; }
    public string? Notes { get; set; }
    public List<StockTransferItem> Items { get; set; } = [];
}
