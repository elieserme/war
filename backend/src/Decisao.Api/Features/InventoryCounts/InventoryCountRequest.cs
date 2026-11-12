using System.Text.Json.Serialization;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.InventoryCounts;

/// <summary>
/// The count of a warehouse: open, counting (after the snapshot of the balances), then closed
/// (adjusts the differences) or cancelled. full: every product with stock control; category:
/// those of categoryId and below; selected: the items given.
/// </summary>
[BodyName("entity")]
public sealed class InventoryCountRequest : IHasId
{
    public Guid? Id { get; init; }
    public Guid? WarehouseId { get; init; }
    public string? Scope { get; init; } = "full";
    public Guid? CategoryId { get; init; }
    public string? Notes { get; init; }
    public List<InventoryCountItemRequest>? Items { get; init; }

    [JsonIgnore]
    public long? RestoredNumber { get; set; }

    [JsonIgnore]
    public string? RestoredCode { get; set; }
}

public sealed class InventoryCountItemRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public Guid? ProductId { get; init; }
}

/// <summary>PUT /v1/inventory-counts/{id}/items: the counted quantities</summary>
[BodyName("counts")]
public sealed class CountsRequest
{
    public List<CountLine?>? Items { get; init; }
}

public sealed class CountLine
{
    public Guid? ProductId { get; init; }
    public decimal? CountedQuantity { get; init; }
}
