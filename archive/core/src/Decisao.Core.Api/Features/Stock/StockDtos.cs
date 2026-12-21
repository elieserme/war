using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Decisao.Core.Api.Features.Stock;

public sealed record StockBalanceItemResponse(
    [property: JsonPropertyName("productId")] Guid ProductId,
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("warehouseId")] Guid WarehouseId,
    [property: JsonPropertyName("warehouseCode")] string WarehouseCode,
    [property: JsonPropertyName("warehouseName")] string WarehouseName,
    [property: JsonPropertyName("storeId")] Guid StoreId,
    [property: JsonPropertyName("quantity")] string Quantity,
    [property: JsonPropertyName("reserved")] string Reserved,
    [property: JsonPropertyName("available")] string Available,
    [property: JsonPropertyName("averageCost")] string? AverageCost,
    [property: JsonPropertyName("minStock")] string MinStock,
    [property: JsonPropertyName("lastMovementAt")] string? LastMovementAt);

public sealed record StockMovementLotItem(
    [property: JsonPropertyName("lotId")] Guid LotId,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("quantity")] string Quantity);

public sealed record StockMovementItemResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("productId")] Guid ProductId,
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("warehouseId")] Guid WarehouseId,
    [property: JsonPropertyName("warehouseCode")] string WarehouseCode,
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("quantity")] string Quantity,
    [property: JsonPropertyName("unitCost")] string? UnitCost,
    [property: JsonPropertyName("totalCost")] string? TotalCost,
    [property: JsonPropertyName("balanceAfter")] string BalanceAfter,
    [property: JsonPropertyName("averageCostAfter")] string? AverageCostAfter,
    [property: JsonPropertyName("sourceType")] string? SourceType,
    [property: JsonPropertyName("sourceId")] Guid? SourceId,
    [property: JsonPropertyName("reversalOf")] Guid? ReversalOf,
    [property: JsonPropertyName("notes")] string? Notes,
    [property: JsonPropertyName("occurredAt")] string OccurredAt,
    [property: JsonPropertyName("createdBy")] Guid? CreatedBy,
    [property: JsonPropertyName("lots")] StockMovementLotItem[] Lots);

public sealed record StockAdjustmentRequest(
    [property: Required] Guid? ProductId,
    [property: Required] Guid? WarehouseId,
    [property: Required] string Direction,
    [property: Required] decimal? Quantity,
    decimal? UnitCost,
    string? Reason,
    [property: StringLength(500)] string? Notes);

public sealed record StockLotItemResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("productId")] Guid ProductId,
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("productName")] string ProductName,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("manufacturedAt")] string? ManufacturedAt,
    [property: JsonPropertyName("expiresAt")] string? ExpiresAt,
    [property: JsonPropertyName("quantity")] string Quantity);

public sealed record InventoryCountLineInput(
    [property: Required] Guid? ProductId,
    [property: Required] decimal? CountedQuantity);

public sealed record InventoryCountItemsRequest(
    [property: Required] InventoryCountLineInput[] Items);
