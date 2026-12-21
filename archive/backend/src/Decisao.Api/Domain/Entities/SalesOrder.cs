// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class SalesOrder : AuditedEntity
{
    public long Number { get; set; }
    public string Code { get; set; } = "";
    public string Channel { get; set; } = "counter";
    public string Status { get; set; } = "draft";
    public Guid? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerDocument { get; set; }
    public Guid StoreId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid? SellerId { get; set; }
    public Guid? CashSessionId { get; set; }
    public Guid? ServiceOrderId { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public DateOnly? DeliveryDate { get; set; }
    public Guid? PaymentTermId { get; set; }
    public decimal Subtotal { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal GeneralDiscountAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal FreightAmount { get; set; }
    public decimal OtherAmount { get; set; }
    public decimal Total { get; set; }
    public decimal TotalCost { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal ChangeAmount { get; set; }
    public string? ShippingAddress { get; set; }
    public string? Notes { get; set; }
    public string? InternalNotes { get; set; }
    public Guid? ApprovedDiscountBy { get; set; }
    public DateTime? ConfirmedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>When it was sold without connection (the desktop, the mobile); null for a sale made online</summary>
    public DateTime? OfflineAt { get; set; }

    /// <summary>Sold offline for more than the stock had: someone checks the stock (POST .../review)</summary>
    public bool StockReview { get; set; }

    /// <summary>Sold offline in a cash session that was closed before the sale arrived</summary>
    public bool LateEntry { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    public List<SalesOrderItem> Items { get; set; } = [];
    public List<SalesOrderPayment> Payments { get; set; } = [];
}
