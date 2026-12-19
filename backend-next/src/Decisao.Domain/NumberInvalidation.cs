namespace Decisao.Domain.Fiscal;

public sealed class NumberInvalidation : EstablishmentRow
{
    public Guid Id { get; init; }
    public Guid ActorId { get; init; }
    public Guid SeriesId { get; init; }
    public int Series { get; init; }
    public required string Cnpj { get; init; }
    public int Year { get; init; }
    public int First { get; init; }
    public int Last { get; init; }
    public required string Request { get; init; }
    public required string SignedXml { get; init; }
    public required string Digest { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public string Status { get; set; } = "pending";
    public DateTime? StartedAt { get; set; }
    public string? Code { get; set; }
    public string? Protocol { get; set; }
    public string? ReplyXml { get; set; }
}
