// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class CompanyDeletion
{
    public string CompanyId { get; set; } = "";
    public string TradeName { get; set; } = "";
    public DateTime? LastAccessAt { get; set; }
    public DateTime DeletedAt { get; set; }
    public int UsersLeft { get; set; }
    public int FilesDeleted { get; set; }
}
