// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Warehouse : AuditedEntity
{
    public Guid StoreId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool AllowSale { get; set; } = true;
    public bool Active { get; set; } = true;
}
