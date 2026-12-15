// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>A lot (with its expiration) or a serial number (a lot of one unit) of a product (04 §6.3)</summary>
public sealed class StockLot : TenantEntity
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string Kind { get; set; } = "lot";
    public string Code { get; set; } = "";
    public DateOnly? ExpirationDate { get; set; }
    public DateOnly? ManufacturingDate { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}
