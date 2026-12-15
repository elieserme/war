using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.SalesOrders;

/// <summary>
/// A sale: draft, quote, confirmed (stock reserved), completed (stock out, money in) or
/// cancelled/expired. On create, "complete": true (write only) completes it with its payments.
/// </summary>
[BodyName("entity")]
public sealed class SalesOrderRequest : IHasId
{
    public Guid? Id { get; init; }
    public string? Channel { get; init; } = "counter";

    /// <summary>On create draft (default) or quote; afterwards changed by the actions only</summary>
    public string? Status { get; init; } = "draft";

    /// <summary>null: the final consumer</summary>
    public Guid? CustomerId { get; init; }

    public string? CustomerName { get; init; }
    public string? CustomerDocument { get; init; }
    public Guid? StoreId { get; init; }

    /// <summary>The default warehouse of the store when not given</summary>
    public Guid? WarehouseId { get; init; }

    /// <summary>The user who creates it when not given</summary>
    public Guid? SellerId { get; init; }

    public DateOnly? IssueDate { get; init; }

    /// <summary>On create, when it was sold without connection (needs sales.offline): gives the issue date</summary>
    public DateTime? OfflineAt { get; init; }

    /// <summary>Of a quote: 15 days after it when not given</summary>
    public DateOnly? ValidUntil { get; init; }

    public DateOnly? DeliveryDate { get; init; }
    public Guid? PaymentTermId { get; init; }

    /// <summary>General discount in percent of the items' total; gives generalDiscountAmount when set</summary>
    public decimal? DiscountPercent { get; init; }

    /// <summary>General discount (beyond the items'), apportioned between them</summary>
    public decimal? GeneralDiscountAmount { get; init; }

    public decimal? FreightAmount { get; init; } = 0m;
    public decimal? OtherAmount { get; init; } = 0m;
    public JsonNode? ShippingAddress { get; init; }
    public string? Notes { get; init; }
    public string? InternalNotes { get; init; }
    public List<SalesOrderItemRequest>? Items { get; init; }
    public List<SalesOrderPaymentRequest>? Payments { get; init; }

    /// <summary>On create, completes the sale with its payments (POS, mobile)</summary>
    public bool? Complete { get; init; }

    /// <summary>The approval of a manager for a discount above the limit (POST /v1/auth/verify-approval)</summary>
    public string? ApprovalToken { get; init; }

    [JsonIgnore]
    public long? RestoredNumber { get; set; }

    [JsonIgnore]
    public string? RestoredCode { get; set; }
}

public sealed class SalesOrderItemRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public Guid? ProductId { get; init; }

    /// <summary>The name of the product when blank</summary>
    public string? Description { get; init; }

    public decimal? Quantity { get; init; }

    /// <summary>The current price of the product (the promotion while it runs) when not given</summary>
    public decimal? UnitPrice { get; init; }

    /// <summary>Gives discountAmount when set</summary>
    public decimal? DiscountPercent { get; init; }

    public decimal? DiscountAmount { get; init; }
    public decimal? CommissionPercent { get; init; } = 0m;
    public string? Notes { get; init; }

    /// <summary>Of a product tracked by lot or serial (04 §6.3): the lots that leave, adding to the quantity; required to complete</summary>
    public List<Stock.LotInput?>? Lots { get; init; }
}

public sealed class SalesOrderPaymentRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public Guid? PaymentMethodId { get; init; }
    public decimal? Amount { get; init; }
    public int? Installments { get; init; } = 1;

    /// <summary>Cash handed over: the change is receivedAmount − amount</summary>
    public decimal? ReceivedAmount { get; init; }

    public string? AuthorizationCode { get; init; }
    public string? CardBrand { get; init; }
    public string? PixTxid { get; init; }

    /// <summary>First due date of a receivable (store credit, bank slip); 30 days after the sale when not given</summary>
    public DateOnly? FirstDueDate { get; init; }

    public string? Notes { get; init; }
}

/// <summary>The body of POST /v1/sales-orders/{id}/complete: the payments replace the sale's</summary>
public sealed class CompleteRequest
{
    public List<SalesOrderPaymentRequest>? Payments { get; init; }
}

/// <summary>The body of a cancel</summary>
[BodyName("cancel")]
public sealed class CancelSaleRequest
{
    public string? Reason { get; init; }
}
