// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class ProductImage : AuditedEntity
{
    public Guid ProductId { get; set; }
    public string? Path { get; set; }
    public string? AltText { get; set; }
    public int SortOrder { get; set; }
}
