// Generated from the Go API migrations (api/db/migrations); the shape of the table.

namespace Decisao.Api.Domain.Entities;

public sealed class CompanyCredit
{
    public Guid Id { get; set; }
    public string CompanyId { get; set; } = "";
    public decimal Amount { get; set; }
    public Guid? InvoiceId { get; set; }
    public string? Reason { get; set; }
    public Guid? AccountId { get; set; }
    public DateTime CreatedAt { get; set; }
}
