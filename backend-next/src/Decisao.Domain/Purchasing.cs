namespace Decisao.Domain.Commercial;

public sealed class PaymentMethod : CatalogRow
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public Guid? FinancialAccountId { get; set; }
    public decimal FeePercent { get; set; }
    public int DaysToSettle { get; set; }
    public int MaxInstallments { get; set; } = 1;
    public bool GeneratesReceivable { get; set; }
    public bool AllowsChange { get; set; }
    public bool AvailableInPos { get; set; } = true;
    public int SortOrder { get; set; }
    public bool Active { get; set; } = true;
}

public sealed record TermPart(int Days, decimal Percent);
public sealed class PaymentTerm : CatalogRow
{
    public string Name { get; set; } = "";
    public TermPart[] Installments { get; set; } = [];
    public bool Active { get; set; } = true;
}

public abstract class PurchaseRow : ICompanyRow
{
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; } = Ids.New();
}

public sealed class Purchase : PurchaseRow
{
    public required string Kind { get; set; }
    public long Number { get; set; }
    public string Status { get; set; } = "draft";
    public Guid ActorId { get; set; }
    public required string Fingerprint { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid StoreId { get; set; }
    public Guid SupplierId { get; set; }
    public string SupplierName { get; set; } = "";
    public Guid? OriginId { get; set; }
    public Guid? PaymentTermId { get; set; }
    public Guid? FinancialCategoryId { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly? ExpectedDate { get; set; }
    public DateOnly? InvoiceDate { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? InvoiceSeries { get; set; }
    public string? InvoiceKey { get; set; }
    public string? InvoiceSnapshot { get; set; }
    public decimal FreightAmount { get; set; }
    public decimal InsuranceAmount { get; set; }
    public decimal OtherCosts { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Total { get; set; }
    public bool GeneratePayable { get; set; }
    public string? Notes { get; set; }
    public string? InternalNotes { get; set; }
    public string Lines { get; set; } = "[]";
    public DateTime? SentAt { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    public Guid? ApprovedPriceListId { get; set; }
}

public sealed class SupplierCode : PurchaseRow
{
    public Guid SupplierId { get; set; }
    public required string Code { get; set; }
    public Guid PackageId { get; set; }
}

public sealed class Payable : PurchaseRow
{
    public Guid ReceiptId { get; set; }
    public int Number { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public decimal Credited { get; set; }
    public decimal Paid { get; set; }
    public bool Cancelled { get; set; }
}

public sealed class ReceiptAllocation : PurchaseRow
{
    public Guid ReceiptId { get; set; }
    public Guid ReceiptLineId { get; set; }
    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public decimal BaseQuantity { get; set; }
    public bool Reversed { get; set; }
}
