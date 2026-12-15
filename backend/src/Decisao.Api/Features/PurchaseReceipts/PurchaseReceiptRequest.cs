using System.Text.Json.Serialization;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.PurchaseReceipts;

/// <summary>A receipt of goods, of an order or not: draft, confirmed or cancelled</summary>
[BodyName("entity")]
public sealed class PurchaseReceiptRequest : IHasId
{
    private readonly string? invoiceKey;

    public Guid? Id { get; init; }

    /// <summary>null: a receipt without an order</summary>
    public Guid? PurchaseOrderId { get; init; }

    public Guid? SupplierId { get; init; }
    public Guid? WarehouseId { get; init; }

    /// <summary>Invoice (NF-e) of the supplier</summary>
    public string? InvoiceNumber { get; init; }

    public string? InvoiceSeries { get; init; }

    /// <summary>The 44 digits of the access key (punctuation is dropped)</summary>
    public string? InvoiceKey
    {
        get => invoiceKey;
        init => invoiceKey = value is null ? null : new string(value.Where(char.IsAsciiDigit).ToArray()) is { Length: > 0 } d ? d : null;
    }

    public DateOnly? InvoiceDate { get; init; }
    public decimal? FreightAmount { get; init; } = 0m;
    public decimal? OtherCosts { get; init; } = 0m;

    /// <summary>On confirm, a payable title with the installments of paymentTermId</summary>
    public bool? GeneratePayable { get; init; } = true;

    public Guid? PaymentTermId { get; init; }

    /// <summary>Category of the payable; "Compras de mercadorias" when not given</summary>
    public Guid? FinancialCategoryId { get; init; }

    public string? Notes { get; init; }
    public List<PurchaseReceiptItemRequest>? Items { get; init; }

    [JsonIgnore]
    public long? RestoredNumber { get; set; }

    [JsonIgnore]
    public string? RestoredCode { get; set; }
}

public sealed class PurchaseReceiptItemRequest : IChildRequest
{
    public Guid? Id { get; init; }

    /// <summary>The item of the order it receives</summary>
    public Guid? PurchaseOrderItemId { get; init; }

    public Guid? ProductId { get; init; }
    public string? Description { get; init; }
    public decimal? Quantity { get; init; }
    public decimal? UnitCost { get; init; }
    public decimal? DiscountAmount { get; init; } = 0m;

    /// <summary>On confirm, the product gets newSalePrice</summary>
    public bool? UpdateSalePrice { get; init; } = false;

    public decimal? NewSalePrice { get; init; }

    /// <summary>Of a product tracked by lot or serial (04 §6.3): the lots, adding to the quantity; required to confirm</summary>
    public List<Stock.LotInput?>? Lots { get; init; }
}
