// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class AuditRevision : TenantEntity
{
    public long Id { get; set; }
    public long Timestamp { get; set; }
    public Guid? UserId { get; set; }
    public List<AuditRecord> Records { get; set; } = [];
}
