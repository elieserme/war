// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>How much of a lot a movement moved</summary>
public sealed class StockMovementLot : TenantEntity
{
    public Guid Id { get; set; }
    public Guid MovementId { get; set; }
    public Guid LotId { get; set; }
    public decimal Quantity { get; set; }
}
