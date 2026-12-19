namespace Decisao.Domain.Fiscal;

public sealed class FiscalDispatch : EstablishmentRow
{
    public Guid DocumentId { get; init; }
    public bool IsReturn { get; init; }
    public required string AccessKey { get; init; }
    public required string Authorizer { get; init; }
    public required string Digest { get; init; }
    public string Status { get; set; } = "pending";
    public int Attempts { get; set; }
    public DateTime NextAttempt { get; set; } = DateTime.UtcNow;
    public string? Code { get; set; }
    public string? Protocol { get; set; }
    public string? ProtocolXml { get; set; }
    public DateTime? CheckedAt { get; set; }
    public string? CancelStatus { get; set; }
    public string? CancelXml { get; set; }
    public string? CancelDigest { get; set; }
    public DateTime? CancelUntil { get; set; }
    public DateTime? CancelNext { get; set; }
    public int CancelAttempts { get; set; }
    public string? CancelCode { get; set; }
    public string? CancelProtocol { get; set; }
    public string? CancelReply { get; set; }
    public string? ServiceCode { get; set; }
}
