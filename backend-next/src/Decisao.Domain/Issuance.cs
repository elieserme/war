namespace Decisao.Domain.Fiscal;

public sealed class LocalDocument : EstablishmentRow
{
    public Guid Id { get; init; }
    public Guid SaleId { get; init; }
    public Guid? ReservationId { get; init; }
    public required string Model { get; init; }
    public required string Category { get; init; }
    public required string Request { get; init; }
    public required string Snapshot { get; init; }
    public string Status { get; set; } = "requested";
    public string? SignedXml { get; set; }
    public string? Digest { get; set; }
    public string? Protocol { get; set; }
    public int Revision { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

public sealed class DocumentEvent : EstablishmentRow
{
    public Guid Id { get; init; }
    public Guid DocumentId { get; init; }
    public Guid ActorId { get; init; }
    public int Revision { get; init; }
    public required string Request { get; init; }
    public required string Action { get; init; }
    public required string Status { get; init; }
    public string? Reason { get; init; }
    public string? Protocol { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

public sealed class FiscalReturn : EstablishmentRow
{
    public Guid Id { get; init; }
    public Guid ActorId { get; init; }
    public Guid? SaleReturnId { get; init; }
    public Guid? PurchaseReturnId { get; init; }
    public Guid? OriginalId { get; init; }
    public required string Request { get; init; }
    public required string Snapshot { get; init; }
    public required string SignedXml { get; init; }
    public required string Digest { get; init; }
    public DateTime CreatedAt { get; init; }
}
