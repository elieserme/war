namespace Decisao.Domain.Commercial;

public sealed class Sale : FinanceRow
{
    public Guid? ServiceOrderId { get; set; }
    public long Number { get; set; }
    public Guid StoreId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid SellerId { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? CashSessionId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerDocument { get; set; }
    public string? Notes { get; set; }
    public string? InternalNotes { get; set; }
    public string Channel { get; set; } = "counter";
    public string Status { get; set; } = "draft";
    public string Fingerprint { get; set; } = "";
    public DateOnly IssueDate { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public Guid? PaymentTermId { get; set; }
    public string? PaymentSchedule { get; set; }
    public DateOnly? DeliveryDate { get; set; }
    public string? ProvisionalCode { get; set; }
    public DateTime? OfflineAt { get; set; }
    public DateTime? ConfirmedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public Guid? ApprovedDiscountBy { get; set; }
    public string? CancelReason { get; set; }
    public string Lines { get; set; } = "[]";
    public string Payments { get; set; } = "[]";
    public decimal Subtotal { get; set; }
    public decimal GeneralDiscountAmount { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal FreightAmount { get; set; }
    public decimal OtherAmount { get; set; }
    public decimal Total { get; set; }
    public decimal ChangeAmount { get; set; }
    public decimal ReturnedAmount { get; set; }
}

public sealed class CashSession : FinanceRow
{
    public Guid StoreId { get; set; }
    public Guid OperatorId { get; set; }
    public Guid FinancialAccountId { get; set; }
    public string Status { get; set; } = "open";
    public DateTime OpenedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAt { get; set; }
    public decimal OpeningAmount { get; set; }
    public decimal Supplies { get; set; }
    public decimal Withdrawals { get; set; }
    public decimal CashSales { get; set; }
    public decimal Refunds { get; set; }
    public decimal? ClosingAmountDeclared { get; set; }
    public string? Notes { get; set; }
    public decimal Expected => OpeningAmount + Supplies - Withdrawals + CashSales - Refunds;
}

public sealed class SaleReturn : FinanceRow
{
    public Guid SaleId { get; set; }
    public Guid ActorId { get; set; }
    public Guid CashSessionId { get; set; }
    public string Reason { get; set; } = "";
    public string Lines { get; set; } = "[]";
    public string Fingerprint { get; set; } = "";
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
