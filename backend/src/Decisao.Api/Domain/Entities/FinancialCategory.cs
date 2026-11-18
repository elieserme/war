// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class FinancialCategory : AuditedEntity
{
    public Guid? ParentId { get; set; }
    public string? Code { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? DreGroup { get; set; }
    public bool IsSystem { get; set; }
    public bool Active { get; set; } = true;
}
