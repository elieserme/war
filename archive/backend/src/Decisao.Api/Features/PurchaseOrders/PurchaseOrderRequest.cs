using System.Text.Json.Serialization;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.PurchaseOrders;

/// <summary>An order to a supplier: draft, sent, partially_received, received or cancelled</summary>
[BodyName("entity")]
public sealed class PurchaseOrderRequest : IHasId
{
    public Guid? Id { get; init; }
    public Guid? SupplierId { get; init; }
    public Guid? StoreId { get; init; }

    /// <summary>Where the goods go; the default warehouse of the store when not given</summary>
    public Guid? WarehouseId { get; init; }

    /// <summary>Today when not given</summary>
    public DateOnly? IssueDate { get; init; }

    public DateOnly? ExpectedDate { get; init; }
    public Guid? PaymentTermId { get; init; }
    public decimal? FreightAmount { get; init; } = 0m;
    public decimal? OtherCosts { get; init; } = 0m;
    public string? Notes { get; init; }
    public string? InternalNotes { get; init; }
    public List<PurchaseOrderItemRequest>? Items { get; init; }

    [JsonIgnore]
    public long? RestoredNumber { get; set; }

    [JsonIgnore]
    public string? RestoredCode { get; set; }
}

public sealed class PurchaseOrderItemRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public Guid? ProductId { get; init; }

    /// <summary>The name of the product when blank</summary>
    public string? Description { get; init; }

    public string? SupplierSku { get; init; }
    public decimal? Quantity { get; init; }
    public decimal? UnitCost { get; init; }
    public decimal? DiscountAmount { get; init; } = 0m;
}

/// <summary>POST /v1/purchase-orders/{id}/cancel</summary>
[BodyName("cancel")]
public sealed class CancelOrderRequest
{
    public string? Reason { get; init; }
}
