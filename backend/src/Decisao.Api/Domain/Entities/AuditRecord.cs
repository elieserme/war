// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class AuditRecord : TenantEntity
{
    public long RevisionId { get; set; }
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    public short RevType { get; set; }
    public string Data { get; set; } = "";
}
