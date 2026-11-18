// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Invitation
{
    public Guid Id { get; set; }
    public string CompanyId { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Name { get; set; }
    public List<Guid> RoleIds { get; set; } = [];
    public List<Guid> StoreIds { get; set; } = [];
    public string TokenHash { get; set; } = "";
    public string Status { get; set; } = "pending";
    public DateTime ExpiresAt { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public Guid? AcceptedUserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
}
