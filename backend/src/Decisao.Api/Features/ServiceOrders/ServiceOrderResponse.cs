using System.Text.Json.Nodes;
using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.ServiceOrders;

/// <summary>passwordHint is null for whom is not the technician (nor sees every order)</summary>
public sealed record EquipmentResponse(Guid Id, string EquipmentType, string? Brand, string? Model, string? SerialNumber, string? Imei,
    string? Accessories, string? Condition, string? PasswordHint, string? Notes);

/// <summary>unitCost is the average cost when the part went out; null without products.view_cost</summary>
public sealed record ServiceItemResponse(Guid Id, short Line, string Kind, Guid ProductId, string Description,
    [property: Scale(4)] decimal Quantity,
    [property: Scale(2)] decimal UnitPrice,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal Total,
    [property: Scale(4)] decimal? UnitCost,
    Guid? TechnicianId, bool StockApplied, IReadOnlyList<Stock.LotView> Lots, string? ServiceCode = null);

/// <summary>A payment of the delivery, with the name and the kind of its method</summary>
public sealed record ServicePaymentResponse(Guid Id, Guid PaymentMethodId, string PaymentMethodName, string PaymentMethodKind,
    [property: Scale(2)] decimal Amount,
    int Installments,
    [property: Scale(2)] decimal? ReceivedAmount,
    string? AuthorizationCode, string? CardBrand, string? PixTxid, DateOnly? FirstDueDate, string? Notes);

/// <summary>A change of status</summary>
public sealed record StatusEntry(Guid Id, DateTime CreatedAt, Guid? CreatedBy, Guid ServiceOrderId, string? FromStatus, string ToStatus,
    string? Notes, DateTime ChangedAt);

public sealed record ServiceOrderResponse(Guid Id, long Number, string Code, string Status, string Priority, Guid CustomerId,
    string? ContactName, string? ContactPhone, Guid StoreId, Guid WarehouseId, Guid? TechnicianId, Guid? AttendantId,
    string ServiceLocation, JsonNode? ServiceAddress, DateTime OpenedAt, DateTime? PromisedAt, DateTime? StartedAt,
    DateTime? CompletedAt, DateTime? DeliveredAt, DateTime? CancelledAt, string? CancelReason, string ReportedIssue,
    string? Diagnosis, string? Solution, string? InternalNotes, string? CustomerNotes, string? ApprovalStatus, DateTime? ApprovedAt,
    string? ApprovedByName, string? ApprovalChannel, int WarrantyDays, DateOnly? WarrantyUntil,
    [property: Scale(2)] decimal SubtotalProducts,
    [property: Scale(2)] decimal SubtotalServices,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal OtherAmount,
    [property: Scale(2)] decimal Total,
    [property: Scale(2)] decimal PaidAmount,
    bool StockReserved, string? CustomerSignaturePath, string? TechnicianSignaturePath, Guid? SalesOrderId, Guid? PaymentTermId,
    IReadOnlyList<EquipmentResponse> Equipments, IReadOnlyList<ServiceItemResponse> Items,
    string? CustomerSignatureUrl, string? TechnicianSignatureUrl, bool Overdue, IReadOnlyList<StatusEntry> History,
    IReadOnlyList<AnswerResponse> Answers, DateTime? OfflineAt, IReadOnlyList<ServicePaymentResponse>? Payments = null);

public sealed record BoardCard(Guid Id, string Code, string Priority, Guid CustomerId, string? CustomerName, Guid? TechnicianId,
    DateTime? PromisedAt, bool Overdue, [property: Scale(2)] decimal Total);

/// <summary>A column of the board: the open orders of a status, at most 50, with the count</summary>
public sealed record BoardColumn(string Status, long Count, List<BoardCard> Orders);
