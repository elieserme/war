using Decisao.Domain.Fiscal;

namespace Decisao.Infrastructure;

internal sealed class AlertRecord : EstablishmentRow
{
    public Guid Id { get; init; }
    public Guid ActorId { get; init; }
    public DateTime CreatedAt { get; init; }
    public required string Kind { get; init; }
    public Guid? JobId { get; init; }
    public Guid? RetryOf { get; init; }
    public string? Recipient { get; init; }
    public string? Reason { get; init; }
    public string? Settings { get; init; }
    public int Occurrences { get; init; }
}
