// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Permission
{
    public string Code { get; set; } = "";
    public string Module { get; set; } = "";
    public string Description { get; set; } = "";
}
