namespace Decisao.Domain.Fiscal;

internal sealed class LocalDocument
{
    public Guid Id { get; init; }
    public required string Model { get; init; }
    public required string Category { get; init; }
    public required string Request { get; init; }
    public required string Snapshot { get; init; }
    public required DateTime CreatedAt { get; init; }
}
