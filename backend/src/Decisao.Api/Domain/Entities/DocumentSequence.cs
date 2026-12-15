// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class DocumentSequence : TenantEntity
{
    public string Key { get; set; } = "";
    public string Prefix { get; set; } = "";
    public short Padding { get; set; }
    public long NextValue { get; set; }
}
