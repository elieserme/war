// Generated from the Go API migrations (api/db/migrations); the shape of the table.

namespace Decisao.Api.Domain.Entities;

public sealed class PlatformAudit
{
    public Guid Id { get; set; }
    public Guid? AccountId { get; set; }
    public string Action { get; set; } = "";
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public string Data { get; set; } = "{}";
    public string? Ip { get; set; }
    public DateTime CreatedAt { get; set; }
}
