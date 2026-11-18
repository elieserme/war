// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class FinancialTransaction : TenantEntity
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid AccountId { get; set; }
    public string Direction { get; set; } = "";
    public decimal Amount { get; set; }
    public DateOnly TransactionDate { get; set; }
    public string Description { get; set; } = "";
    public Guid? CategoryId { get; set; }
    public Guid? CostCenterId { get; set; }
    public Guid? PartnerId { get; set; }
    public Guid? InstallmentId { get; set; }
    public decimal? PrincipalAmount { get; set; }
    public decimal? InterestAmount { get; set; }
    public decimal? FineAmount { get; set; }
    public decimal? DiscountAmount { get; set; }
    public Guid? TransferId { get; set; }
    public Guid? CashSessionId { get; set; }
    public string Kind { get; set; } = "";
    public Guid? ReversalOf { get; set; }
    public DateTime? ReversedAt { get; set; }
    public bool Reconciled { get; set; }
    public decimal BalanceAfter { get; set; }
}
