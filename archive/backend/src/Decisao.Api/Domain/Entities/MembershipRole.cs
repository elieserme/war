// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class MembershipRole : TenantEntity
{
    public Guid MembershipId { get; set; }
    public Guid RoleId { get; set; }
}
