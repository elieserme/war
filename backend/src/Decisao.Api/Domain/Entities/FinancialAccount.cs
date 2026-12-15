// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class FinancialAccount : AuditedEntity
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public Guid? StoreId { get; set; }
    public string? BankCode { get; set; }
    public string? BankName { get; set; }
    public string? Agency { get; set; }
    public string? AccountNumber { get; set; }
    public string? PixKey { get; set; }
    public decimal OpeningBalance { get; set; }
    public DateOnly OpeningDate { get; set; }
    public decimal CurrentBalance { get; set; }
    public string? Color { get; set; }
    public bool Active { get; set; } = true;
}
