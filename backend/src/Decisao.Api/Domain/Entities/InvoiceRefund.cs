// Generated from the Go API migrations (api/db/migrations); the shape of the table.

namespace Decisao.Api.Domain.Entities;

public sealed class InvoiceRefund
{
    public Guid Id { get; set; }
    public Guid InvoiceId { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
    public string? MpRefundId { get; set; }
    public Guid? AccountId { get; set; }
    public DateTime CreatedAt { get; set; }
}
