// Generated from the Go API migrations (api/db/migrations); the shape of the table.

namespace Decisao.Api.Domain.Entities;

public sealed class PaymentEvent
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public string Topic { get; set; } = "";
    public string? ResourceId { get; set; }
    public string Payload { get; set; } = "";
    public DateTime ReceivedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public string? Error { get; set; }
}
