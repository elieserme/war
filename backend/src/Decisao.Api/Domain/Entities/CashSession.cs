// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class CashSession : AuditedEntity
{
    public Guid StoreId { get; set; }
    public Guid FinancialAccountId { get; set; }
    public Guid OperatorId { get; set; }
    public string Status { get; set; } = "open";
    public DateTime OpenedAt { get; set; }
    public decimal OpeningAmount { get; set; }
    public DateTime? ClosedAt { get; set; }
    public decimal? ClosingAmountDeclared { get; set; }
    public decimal? ClosingAmountExpected { get; set; }
    public decimal? Difference { get; set; }
    public string? ClosingSummary { get; set; }

    /// <summary>The cash of the offline sales that arrived after the closing</summary>
    public decimal LateCash { get; set; }
    public string? Notes { get; set; }
}
