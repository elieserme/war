// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>The balance of a lot in a warehouse: where the lot is</summary>
public sealed class StockLotBalance : TenantEntity
{
    public Guid Id { get; set; }
    public Guid LotId { get; set; }
    public Guid ProductId { get; set; }
    public Guid WarehouseId { get; set; }
    public decimal Quantity { get; set; }
    public DateTime UpdatedAt { get; set; }
}
