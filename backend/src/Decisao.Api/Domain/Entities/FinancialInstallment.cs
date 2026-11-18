// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class FinancialInstallment : AuditedEntity
{
    public Guid TitleId { get; set; }
    public short InstallmentNumber { get; set; }
    public short InstallmentsCount { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal InterestAmount { get; set; }
    public decimal FineAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal FeeAmount { get; set; }
    public string Status { get; set; } = "open";
    public Guid? PaymentMethodId { get; set; }
    public DateOnly? PaidAt { get; set; }
    public string? BarCode { get; set; }
    public string? PixCopyPaste { get; set; }
}
