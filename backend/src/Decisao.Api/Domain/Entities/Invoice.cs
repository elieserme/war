// Generated from the Go API migrations (api/db/migrations); the shape of the table.

namespace Decisao.Api.Domain.Entities;

public sealed class Invoice
{
    public Guid Id { get; set; }
    public long Number { get; set; }
    public string CompanyId { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public Guid PlanId { get; set; }
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public decimal Amount { get; set; }
    public decimal Discount { get; set; } = 0;
    public decimal CreditApplied { get; set; } = 0;
    public decimal Total { get; set; }
    public decimal Refunded { get; set; } = 0;
    public decimal? PaidAmount { get; set; }
    public string Status { get; set; } = "";
    public DateTime DueAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? PaymentMethod { get; set; }
    public string? MpPaymentId { get; set; }
    public string? PendingPaymentId { get; set; }
    public string? Note { get; set; }
    public DateTime? DueSoonSentAt { get; set; }
    public DateTime? OverdueSentAt { get; set; }
    public DateTime? ReadOnlySentAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
