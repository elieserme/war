// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Unit : AuditedEntity
{
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";
    public short Decimals { get; set; }
}
