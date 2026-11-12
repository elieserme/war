// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class PaymentMethod : AuditedEntity
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public Guid? FinancialAccountId { get; set; }
    public decimal FeePercent { get; set; }
    public int DaysToSettle { get; set; }
    public short MaxInstallments { get; set; } = 1;
    public bool GeneratesReceivable { get; set; }
    public bool AllowsChange { get; set; }
    public bool AvailableInPos { get; set; } = true;
    public int SortOrder { get; set; }
    public bool Active { get; set; } = true;
}
