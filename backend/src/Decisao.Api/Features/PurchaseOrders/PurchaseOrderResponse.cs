using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.PurchaseOrders;

public sealed record PurchaseOrderItemResponse(Guid Id, short Line, Guid ProductId, string Description, string? SupplierSku,
    [property: Scale(4)] decimal Quantity,
    [property: Scale(4)] decimal ReceivedQuantity,
    [property: Scale(4)] decimal UnitCost,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal Total);

public sealed record PurchaseOrderResponse(Guid Id, long Number, string Code, Guid SupplierId, Guid StoreId, Guid WarehouseId,
    string Status, DateOnly IssueDate, DateOnly? ExpectedDate, Guid? PaymentTermId,
    [property: Scale(2)] decimal Subtotal,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal FreightAmount,
    [property: Scale(2)] decimal OtherCosts,
    [property: Scale(2)] decimal Total,
    string? Notes, string? InternalNotes, DateTime? SentAt, DateTime? CancelledAt, string? CancelReason,
    IReadOnlyList<PurchaseOrderItemResponse> Items);
