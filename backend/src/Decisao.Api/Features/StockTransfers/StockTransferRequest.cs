using System.Text.Json.Serialization;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.StockTransfers;

/// <summary>A transfer between warehouses: draft, then completed or cancelled</summary>
[BodyName("entity")]
public sealed class StockTransferRequest : IHasId
{
    public Guid? Id { get; init; }
    public Guid? FromWarehouseId { get; init; }
    public Guid? ToWarehouseId { get; init; }
    public string? Notes { get; init; }
    public List<StockTransferItemRequest>? Items { get; init; }

    /// <summary>The number and code of a restored transfer</summary>
    [JsonIgnore]
    public long? RestoredNumber { get; set; }

    [JsonIgnore]
    public string? RestoredCode { get; set; }
}

public sealed class StockTransferItemRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public Guid? ProductId { get; init; }
    public decimal? Quantity { get; init; }

    /// <summary>Of a product tracked by lot or serial (04 §6.3): the lots that go, adding to the quantity; required to complete</summary>
    public List<Stock.LotInput?>? Lots { get; init; }
}
