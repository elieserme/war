// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Membership : AuditedEntity
{
    public Guid UserId { get; set; }
    public string Status { get; set; } = "active";
    public bool IsOwner { get; set; }
    public string? JobTitle { get; set; }
    public decimal CommissionPercent { get; set; }
    public Guid? DefaultStoreId { get; set; }
    public DateTime JoinedAt { get; set; }
    public List<MembershipRole> Roles { get; set; } = [];
    public List<MembershipStore> Stores { get; set; } = [];
}
