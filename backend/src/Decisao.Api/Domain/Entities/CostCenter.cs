// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class CostCenter : AuditedEntity
{
    public string? Code { get; set; }
    public string Name { get; set; } = "";
    public bool Active { get; set; } = true;
}
