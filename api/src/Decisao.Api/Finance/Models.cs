using Decisao.Api.Core;
using Decisao.Api.Registers;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Finance;

// Cost center of the financial titles (03 §10)
public sealed class CostCenter : TenantModel
{
    [Size(max: 50)]
    public string? Code { get; set; }

    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    public bool Active { get; set; } = true;
}

// Cash, bank or wallet account where the money is (03 §10)
public sealed class FinancialAccount : TenantModel
{
    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    [NotNull, Pattern("cash|checking|savings|digital_wallet|card_receivables|investment")]
    public string? Kind { get; set; }

    // Optional store of the account (e.g. the cash of a store)
    public Guid? StoreId { get; set; }

    // COMPE code of the bank
    [Pattern("[0-9]{3}")]
    public string? BankCode { get; set; }

    [Size(max: 255)]
    public string? BankName { get; set; }

    [Size(max: 20)]
    public string? Agency { get; set; }

    [Size(max: 30)]
    public string? AccountNumber { get; set; }

    [Size(max: 255)]
    public string? PixKey { get; set; }

    [Digits(13, 2), Precision(15, 2)]
    public decimal OpeningBalance { get; set; } = 0.00m;

    public DateOnly OpeningDate { get; set; } = Clock.Today();

    // Kept by the financial transactions: read only in the API, and not audited (the statement is its history)
    [ReadOnlyApi, NotAudited, Precision(15, 2)]
    public decimal CurrentBalance { get; set; } = 0.00m;

    [Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})")]
    public string? Color { get; set; }

    public bool Active { get; set; } = true;
}

// Chart of accounts: income and expense categories in a tree (03 §10)
public sealed class FinancialCategory : TenantModel
{
    // The API checks it exists and has the same kind
    public Guid? ParentId { get; set; }

    // '1.01'
    [Size(max: 50)]
    public string? Code { get; set; }

    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    [NotNull, Pattern("income|expense")]
    public string? Kind { get; set; }

    [Pattern("gross_revenue|deductions|cogs|operating_expenses|financial_income|financial_expenses|other")]
    public string? DreGroup { get; set; }

    // The categories of the tenant seed (02 §11): they cannot be deleted
    [ReadOnlyApi]
    public bool IsSystem { get; set; }

    public bool Active { get; set; } = true;
}

/// <summary>
/// Account receivable or payable (03 §10). The status follows the installments (04 §11.6);
/// the titles of sales and purchase receipts are made by them (sourceType).
/// </summary>
public sealed class FinancialTitle : TenantModel, IPresentable
{
    [ReadOnlyApi]
    public long? Number { get; set; }

    // TIT-000001
    [ReadOnlyApi]
    public string? Code { get; set; }

    [NotNull, Pattern("receivable|payable")]
    public string? Kind { get; set; }

    public Guid? PartnerId { get; set; }

    [NotBlank, Size(max: 255)]
    public string? Description { get; set; }

    [NotNull]
    public Guid? CategoryId { get; set; }

    public Guid? CostCenterId { get; set; }

    public Guid? StoreId { get; set; }

    public DateOnly IssueDate { get; set; } = Clock.Today();

    // Accrual date (DRE); the issue date when not given
    public DateOnly? CompetenceDate { get; set; }

    [NotNull, DecimalMin("0", false), Digits(13, 2), Precision(15, 2)]
    public decimal? TotalAmount { get; set; }

    [ReadOnlyApi, Precision(15, 2)]
    public decimal PaidAmount { get; set; } = 0.00m;

    // open, partial, paid or cancelled
    [ReadOnlyApi]
    public string Status { get; set; } = "open";

    [Size(max: 60)]
    public string? DocumentNumber { get; set; }

    // manual, sales_order, purchase_receipt or service_order
    [ReadOnlyApi]
    public string SourceType { get; set; } = "manual";

    [ReadOnlyApi]
    public Guid? SourceId { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? CancelledAt { get; set; }

    [ReadOnlyApi]
    public string? CancelReason { get; set; }

    // Instead of the installments: split the total by the term, counting from firstDueDate (or the issue date)
    [Transient, WriteOnlyApi]
    public Guid? PaymentTermId { get; set; }

    [Transient, WriteOnlyApi]
    public DateOnly? FirstDueDate { get; set; }

    [Size(max: 48), Valid]
    public List<FinancialInstallment> Installments { get; set; } = [];

    public void Prepare() => Installments.Sort((a, b) => a.InstallmentNumber.CompareTo(b.InstallmentNumber));
}

// An installment of a title (03 §10): paid by settlements, reopened by their reversal
public sealed class FinancialInstallment : ChildModel
{
    [ReadOnlyApi]
    public short InstallmentNumber { get; set; }

    [ReadOnlyApi]
    public short InstallmentsCount { get; set; }

    [NotNull]
    public DateOnly? DueDate { get; set; }

    [NotNull, DecimalMin("0", false), Digits(13, 2), Precision(15, 2)]
    public decimal? Amount { get; set; }

    // Principal settled so far (with what the discounts waived)
    [ReadOnlyApi, Precision(15, 2)]
    public decimal PaidAmount { get; set; } = 0.00m;

    [ReadOnlyApi, Precision(15, 2)]
    public decimal InterestAmount { get; set; } = 0.00m;

    [ReadOnlyApi, Precision(15, 2)]
    public decimal FineAmount { get; set; } = 0.00m;

    [ReadOnlyApi, Precision(15, 2)]
    public decimal DiscountAmount { get; set; } = 0.00m;

    // Card fee of a sale
    [ReadOnlyApi, Precision(15, 2)]
    public decimal FeeAmount { get; set; } = 0.00m;

    // open, partial, paid or cancelled; overdue is computed
    [ReadOnlyApi]
    public string Status { get; set; } = "open";

    public Guid? PaymentMethodId { get; set; }

    [ReadOnlyApi]
    public DateOnly? PaidAt { get; set; }

    [Size(max: 100)]
    public string? BarCode { get; set; }

    [Size(max: 1000)]
    public string? PixCopyPaste { get; set; }

    public decimal? Remaining => Amount - PaidAmount;

    public bool Overdue => Status is "open" or "partial" && DueDate is { } due && due < Clock.Today();
}

/// <summary>
/// An entry in the statement of an account (03 §10), immutable: a correction is a reversal.
/// Not audited, as it is the history itself.
/// </summary>
public sealed class FinancialTransaction : ITenantEntity
{
    public const string Credit = "credit";
    public const string Debit = "debit";

    public Guid Id { get; set; } = Ids.New();

    [Hidden]
    public string TenantId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = Clock.Now();
    public Guid? CreatedBy { get; set; }
    public Guid AccountId { get; set; }
    public string Direction { get; set; } = Credit;

    [Precision(15, 2)]
    public decimal Amount { get; set; }

    // The cash date
    public DateOnly TransactionDate { get; set; }
    public string Description { get; set; } = "";
    public Guid? CategoryId { get; set; }
    public Guid? CostCenterId { get; set; }
    public Guid? PartnerId { get; set; }

    // Settlement of an installment: the principal, interest, fine and discount in amount
    public Guid? InstallmentId { get; set; }

    [Precision(15, 2)]
    public decimal? PrincipalAmount { get; set; }

    [Precision(15, 2)]
    public decimal? InterestAmount { get; set; }

    [Precision(15, 2)]
    public decimal? FineAmount { get; set; }

    [Precision(15, 2)]
    public decimal? DiscountAmount { get; set; }
    public Guid? TransferId { get; set; }
    public Guid? CashSessionId { get; set; }

    // settlement, manual, transfer, cash_opening, cash_withdrawal, cash_supply, cash_closing_adjustment, fee or reversal
    public string Kind { get; set; } = "manual";
    public Guid? ReversalOf { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }
    public bool Reconciled { get; set; }

    [Precision(15, 2)]
    public decimal BalanceAfter { get; set; }

    // credit adds, debit takes
    public decimal Signed() => Direction == Credit ? Amount : -Amount;
}

// Money moved between two accounts: a debit and a credit of kind transfer (04 §11.6)
public sealed class FinancialTransfer : TenantModel
{
    [NotNull]
    public Guid? FromAccountId { get; set; }

    [NotNull]
    public Guid? ToAccountId { get; set; }

    [NotNull, DecimalMin("0", false), Digits(13, 2), Precision(15, 2)]
    public decimal? Amount { get; set; }

    public DateOnly TransferDate { get; set; } = Clock.Today();

    [Size(max: 255)]
    public string? Description { get; set; }
}

public static class FinanceSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<CostCenter>();
        model.Entity<FinancialAccount>(e =>
        {
            e.Property(a => a.Kind).HasMaxLength(20);
            e.Property(a => a.BankCode).HasMaxLength(3).IsFixedLength();
            e.Property(a => a.Color).HasMaxLength(7);
            e.References<FinancialAccount, Store>(nameof(FinancialAccount.StoreId));
        });
        model.Entity<FinancialCategory>(e =>
        {
            e.Property(c => c.Kind).HasMaxLength(20);
            e.Property(c => c.DreGroup).HasMaxLength(30);
            e.HasIndex(c => c.ParentId);
            e.References<FinancialCategory, FinancialCategory>(nameof(FinancialCategory.ParentId));
        });
        model.Entity<FinancialTitle>(e =>
        {
            e.UniqueInTenant(nameof(FinancialTitle.Number));
            e.Property(t => t.Number).IsRequired();
            e.Property(t => t.Code).HasMaxLength(30).IsRequired();
            e.Property(t => t.Kind).HasMaxLength(10);
            e.Property(t => t.Status).HasMaxLength(10);
            e.Property(t => t.SourceType).HasMaxLength(20);
            e.Property(t => t.CompetenceDate).IsRequired();
            e.Property(t => t.CancelReason).HasMaxLength(1000);
            e.HasIndex(t => new { t.SourceType, t.SourceId });
            e.HasIndex(t => t.PartnerId);
            e.References<FinancialTitle, Partner>(nameof(FinancialTitle.PartnerId));
            e.References<FinancialTitle, FinancialCategory>(nameof(FinancialTitle.CategoryId));
            e.References<FinancialTitle, CostCenter>(nameof(FinancialTitle.CostCenterId));
            e.References<FinancialTitle, Store>(nameof(FinancialTitle.StoreId));
            e.Children(t => t.Installments, "TitleId");
        });
        model.Entity<FinancialInstallment>(e =>
        {
            e.UniqueInTenant("TitleId", nameof(FinancialInstallment.InstallmentNumber));
            e.HasIndex(i => new { i.Status, i.DueDate });
            e.Property(i => i.Status).HasMaxLength(10);
            e.References<FinancialInstallment, PaymentMethod>(nameof(FinancialInstallment.PaymentMethodId));
        });
        model.Entity<FinancialTransaction>(e =>
        {
            e.HasIndex(t => new { t.AccountId, t.TransactionDate }).IsDescending(false, true);
            e.HasIndex(t => t.InstallmentId);
            e.HasIndex(t => t.CashSessionId);
            e.HasIndex(t => t.TransferId);
            e.Property(t => t.Direction).HasMaxLength(6);
            e.Property(t => t.Description).HasMaxLength(255);
            e.Property(t => t.Kind).HasMaxLength(30);
            e.References<FinancialTransaction, FinancialAccount>(nameof(FinancialTransaction.AccountId));
            e.References<FinancialTransaction, FinancialCategory>(nameof(FinancialTransaction.CategoryId));
            e.References<FinancialTransaction, CostCenter>(nameof(FinancialTransaction.CostCenterId));
            e.References<FinancialTransaction, Partner>(nameof(FinancialTransaction.PartnerId));
            e.References<FinancialTransaction, FinancialInstallment>(nameof(FinancialTransaction.InstallmentId));
            e.References<FinancialTransaction, Sales.CashSession>(nameof(FinancialTransaction.CashSessionId));
            e.References<FinancialTransaction, FinancialTransaction>(nameof(FinancialTransaction.ReversalOf));
        });
        model.Entity<FinancialTransfer>(e =>
        {
            e.References<FinancialTransfer, FinancialAccount>(nameof(FinancialTransfer.FromAccountId));
            e.References<FinancialTransfer, FinancialAccount>(nameof(FinancialTransfer.ToAccountId));
            e.ToTable(t => t.HasCheckConstraint("ck_financial_transfer_accounts", "from_account_id <> to_account_id"));
        });
    }
}
