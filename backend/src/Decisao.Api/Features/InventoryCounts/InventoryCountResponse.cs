using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.InventoryCounts;

/// <summary>expectedQuantity is the balance when the count started; difference = counted − expected (null while not counted)</summary>
public sealed record InventoryCountItemResponse(Guid Id, Guid ProductId,
    [property: Scale(4)] decimal? ExpectedQuantity,
    [property: Scale(4)] decimal? CountedQuantity,
    Guid? CountedBy, DateTime? CountedAt,
    [property: Scale(4)] decimal? Difference);

public sealed record InventoryCountResponse(Guid Id, long Number, string Code, Guid WarehouseId, string Scope, Guid? CategoryId,
    string Status, DateTime? StartedAt, DateTime? ClosedAt, string? Notes, IReadOnlyList<InventoryCountItemResponse> Items);
