using System.Text.Json.Nodes;
using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.SalesOrders;

/// <summary>unitCost is the average cost when the sale was completed; null without products.view_cost</summary>
public sealed record SalesOrderItemResponse(Guid Id, short Line, Guid ProductId, string Description, string? UnitCode,
    [property: Scale(4)] decimal Quantity,
    [property: Scale(2)] decimal UnitPrice,
    [property: Scale(4)] decimal DiscountPercent,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal ApportionedDiscount,
    [property: Scale(2)] decimal Total,
    [property: Scale(4)] decimal? UnitCost,
    [property: Scale(4)] decimal CommissionPercent,
    string? Notes,
    IReadOnlyList<Stock.LotView> Lots);

public sealed record SalesOrderPaymentResponse(Guid Id, Guid PaymentMethodId,
    [property: Scale(2)] decimal Amount,
    short Installments,
    [property: Scale(2)] decimal? ReceivedAmount,
    string? AuthorizationCode, string? CardBrand, string? PixTxid, DateOnly? FirstDueDate, string? Notes);

/// <summary>totalCost is null without products.view_cost</summary>
public sealed record SalesOrderResponse(Guid Id, long Number, string Code, string Channel, string Status, Guid? CustomerId,
    string? CustomerName, string? CustomerDocument, Guid StoreId, Guid WarehouseId, Guid? SellerId, Guid? CashSessionId,
    Guid? ServiceOrderId, DateOnly IssueDate, DateOnly? ValidUntil, DateOnly? DeliveryDate, Guid? PaymentTermId,
    [property: Scale(2)] decimal Subtotal,
    [property: Scale(4)] decimal DiscountPercent,
    [property: Scale(2)] decimal GeneralDiscountAmount,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal FreightAmount,
    [property: Scale(2)] decimal OtherAmount,
    [property: Scale(2)] decimal Total,
    [property: Scale(2)] decimal? TotalCost,
    [property: Scale(2)] decimal PaidAmount,
    [property: Scale(2)] decimal ChangeAmount,
    JsonNode? ShippingAddress, string? Notes, string? InternalNotes, Guid? ApprovedDiscountBy, DateTime? ConfirmedAt,
    DateTime? CompletedAt, DateTime? CancelledAt, string? CancelReason, DateTime? OfflineAt, bool StockReview, bool LateEntry,
    IReadOnlyList<SalesOrderItemResponse> Items, IReadOnlyList<SalesOrderPaymentResponse> Payments);
