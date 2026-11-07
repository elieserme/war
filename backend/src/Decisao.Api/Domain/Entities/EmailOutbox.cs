// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class EmailOutbox
{
    public Guid Id { get; set; }
    public string? CompanyId { get; set; }
    public string ToEmail { get; set; } = "";
    public string Template { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public string Status { get; set; } = "pending";
    public short Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTime SendAfter { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime CreatedAt { get; set; }
}
