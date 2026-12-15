// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class FinancialTitle : AuditedEntity
{
    public long Number { get; set; }
    public string Code { get; set; } = "";
    public string Kind { get; set; } = "";
    public Guid? PartnerId { get; set; }
    public string Description { get; set; } = "";
    public Guid CategoryId { get; set; }
    public Guid? CostCenterId { get; set; }
    public Guid? StoreId { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly CompetenceDate { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public string Status { get; set; } = "open";
    public string? DocumentNumber { get; set; }
    public string SourceType { get; set; } = "manual";
    public Guid? SourceId { get; set; }
    public string? Notes { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }

    /// <summary>Of a title of a series (the body's repeat): {frequency, count, number, firstTitleId} (jsonb)</summary>
    public string? Recurrence { get; set; }
    public List<FinancialInstallment> Installments { get; set; } = [];
}
