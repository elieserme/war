// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class UserCompany
{
    public Guid MembershipId { get; set; }
    public Guid UserId { get; set; }
    public string CompanyId { get; set; } = "";
    public string Status { get; set; } = "";
    public List<string> Roles { get; set; } = [];
}
