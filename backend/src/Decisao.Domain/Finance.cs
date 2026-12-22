using System.Text.Json.Serialization;

namespace Decisao.Domain.Commercial;

public abstract class FinanceRow : ICompanyRow
{
    [JsonIgnore] public Guid TenantId { get; set; }
    [JsonIgnore] public Guid CompanyId { get; set; }
    public Guid Id { get; set; } = Ids.New();
}

public sealed class FinanceAccount : FinanceRow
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
    public DateOnly? OpeningDate { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class FinanceCategory : FinanceRow
{
    public string? Code { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? DreGroup { get; set; }
    public Guid? ParentId { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class CostCenter : FinanceRow
{
    public string? Code { get; set; }
    public string Name { get; set; } = "";
    public bool Active { get; set; } = true;
}

public sealed class FinanceTitle : FinanceRow
{
    public long Number { get; set; }
    public Guid? ReceiptId { get; set; }
    public Guid? ServiceOrderId { get; set; }
    public Guid? SaleId { get; set; }
    public Guid? StoreId { get; set; }
    public Guid? PartnerId { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid? CostCenterId { get; set; }
    public string Kind { get; set; } = "";
    public string Description { get; set; } = "";
    public string? DocumentNumber { get; set; }
    public string? Notes { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly CompetenceDate { get; set; }
    public decimal TotalAmount { get; set; }
    public string Status { get; set; } = "open";
    public string? CancelReason { get; set; }
}

public sealed class Installment : FinanceRow
{
    public Guid TitleId { get; set; }
    public Guid? PaymentMethodId { get; set; }
    public int Number { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public decimal Paid { get; set; }
    public decimal Credited { get; set; }
    public bool Cancelled { get; set; }
    public decimal Remaining => Cancelled ? 0 : Amount - Paid - Credited;
}

// Signed account movement. Corrections append another row.
public sealed class CashEntry : FinanceRow
{
    public Guid AccountId { get; set; }
    public Guid? InstallmentId { get; set; }
    public Guid? PaymentMethodId { get; set; }
    public string? PaymentMethodName { get; set; }
    public Guid? CashSessionId { get; set; }
    public Guid? SaleId { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid? CostCenterId { get; set; }
    public Guid? ReversalOf { get; set; }
    public Guid OperationId { get; set; }
    public Guid ActorId { get; set; }
    public string Description { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public DateOnly Date { get; set; }
    public decimal Delta { get; set; }
    public decimal Principal { get; set; }
    public decimal Interest { get; set; }
    public decimal Fine { get; set; }
    public decimal Discount { get; set; }
    public decimal Fee { get; set; }
}

public sealed class BankLine : FinanceRow
{
    public Guid AccountId { get; set; }
    public string FitId { get; set; } = "";
    public DateOnly Date { get; set; }
    public decimal Amount { get; set; }
    public Guid? EntryId { get; set; }
}

// A pair by construction. One event may contain several pairs in BRL.
public sealed class LedgerPair : FinanceRow
{
    public Guid EventId { get; set; }
    public Guid? StoreId { get; set; }
    public Guid ActorId { get; set; }
    public Guid CorrelationId { get; set; }
    public DateOnly Date { get; set; }
    public string Kind { get; set; } = "";
    public string Debit { get; set; } = "";
    public string Credit { get; set; } = "";
    public decimal Amount { get; set; }
}
