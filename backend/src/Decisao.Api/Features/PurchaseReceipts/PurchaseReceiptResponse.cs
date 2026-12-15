using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.PurchaseReceipts;

/// <summary>apportionedCosts is the share of the freight and other costs of the item, by its value</summary>
public sealed record PurchaseReceiptItemResponse(Guid Id, Guid? PurchaseOrderItemId, Guid ProductId, string Description,
    [property: Scale(4)] decimal Quantity,
    [property: Scale(4)] decimal UnitCost,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal ApportionedCosts,
    [property: Scale(2)] decimal Total,
    bool UpdateSalePrice,
    [property: Scale(2)] decimal? NewSalePrice,
    IReadOnlyList<Stock.LotView> Lots);

public sealed record PurchaseReceiptResponse(Guid Id, long Number, string Code, Guid? PurchaseOrderId, Guid SupplierId, Guid WarehouseId,
    string Status, string? InvoiceNumber, string? InvoiceSeries, string? InvoiceKey, DateOnly? InvoiceDate, DateTime? ReceivedAt,
    [property: Scale(2)] decimal Subtotal,
    [property: Scale(2)] decimal DiscountAmount,
    [property: Scale(2)] decimal FreightAmount,
    [property: Scale(2)] decimal OtherCosts,
    [property: Scale(2)] decimal Total,
    bool GeneratePayable, Guid? PaymentTermId, Guid? FinancialCategoryId, string? Notes,
    IReadOnlyList<PurchaseReceiptItemResponse> Items);
