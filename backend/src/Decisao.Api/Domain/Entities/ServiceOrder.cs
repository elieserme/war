// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class ServiceOrder : AuditedEntity
{
    public long Number { get; set; }
    public string Code { get; set; } = "";
    public string Status { get; set; } = "open";
    public string Priority { get; set; } = "normal";
    public Guid CustomerId { get; set; }
    public string? ContactName { get; set; }
    public string? ContactPhone { get; set; }
    public Guid StoreId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid? TechnicianId { get; set; }
    public Guid? AttendantId { get; set; }
    public string ServiceLocation { get; set; } = "in_store";
    public string? ServiceAddress { get; set; }
    public DateTime OpenedAt { get; set; }
    public DateTime? PromisedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    public string ReportedIssue { get; set; } = "";
    public string? Diagnosis { get; set; }
    public string? Solution { get; set; }
    public string? InternalNotes { get; set; }
    public string? CustomerNotes { get; set; }
    public string? ApprovalStatus { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ApprovedByName { get; set; }
    public string? ApprovalChannel { get; set; }
    public int WarrantyDays { get; set; } = 90;
    public DateOnly? WarrantyUntil { get; set; }
    public decimal SubtotalProducts { get; set; }
    public decimal SubtotalServices { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal OtherAmount { get; set; }
    public decimal Total { get; set; }
    public decimal PaidAmount { get; set; }
    public bool StockReserved { get; set; }
    public string? CustomerSignaturePath { get; set; }
    public string? TechnicianSignaturePath { get; set; }
    public Guid? SalesOrderId { get; set; }
    public Guid? PaymentTermId { get; set; }
    /// <summary>When it was opened without connection (the desktop, the mobile): 13 §4.3</summary>
    public DateTime? OfflineAt { get; set; }

    public List<ServiceOrderEquipment> Equipment { get; set; } = [];

    /// <summary>The questionnaire of the opening (ServiceOrderAnswers)</summary>
    public List<ServiceOrderAnswer> Answers { get; set; } = [];
    public List<ServiceOrderItem> Items { get; set; } = [];
    public List<ServiceOrderStatusHistory> StatusHistory { get; set; } = [];

    /// <summary>The payments of the delivery; none before it, or when it was on a payment term</summary>
    public List<ServiceOrderPayment> Payments { get; set; } = [];
}
