using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.Products;

/// <summary>A product or service of the catalog (03 §5); averageCost is kept by the stock</summary>
[BodyName("entity")]
public sealed class ProductRequest : IHasId
{
    private readonly string? sku;
    private readonly string? barcode;

    public Guid? Id { get; init; }

    /// <summary>The image of the deleted record, set by a restore (the files are kept)</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? RestoredImagePath { get; set; }

    /// <summary>product or service</summary>
    public string? Kind { get; init; } = "product";

    /// <summary>Internal code, kept in upper case</summary>
    public string? Sku { get => sku; init => sku = value?.Trim().ToUpperInvariant(); }

    /// <summary>GTIN/EAN with 8, 12, 13 or 14 digits</summary>
    public string? Barcode { get => barcode; init => barcode = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); }

    public string? Name { get; init; }
    public string? Description { get; init; }
    public Guid? CategoryId { get; init; }
    public Guid? BrandId { get; init; }
    public Guid? UnitId { get; init; }

    /// <summary>Last purchase cost; null (or a caller without products.view_cost) keeps the stored one</summary>
    public decimal? CostPrice { get; init; } = 0m;

    public decimal SalePrice { get; init; }
    public decimal? PromoPrice { get; init; }
    public DateTime? PromoStartsAt { get; init; }
    public DateTime? PromoEndsAt { get; init; }
    public decimal? MarkupPercent { get; init; }

    /// <summary>Services never control stock</summary>
    public bool ControlsStock { get; init; } = true;

    /// <summary>none, serial (each unit has its serial number) or lot (lot with expiration date): a tracked product moves its stock by lot or serial (04 §6.3)</summary>
    public string? Tracking { get; init; } = "none";

    public decimal MinStock { get; init; }
    public decimal? MaxStock { get; init; }
    public decimal? WeightKg { get; init; }
    public decimal? WidthCm { get; init; }
    public decimal? HeightCm { get; init; }
    public decimal? DepthCm { get; init; }

    /// <summary>Shelf or aisle</summary>
    public string? Location { get; init; }

    public string? Ncm { get; init; }
    public string? Cest { get; init; }
    public string? CfopDefault { get; init; }
    public short Origin { get; init; }
    public string? CstCsosn { get; init; }

    /// <summary>LC 116 code of a service</summary>
    public string? ServiceCode { get; init; }

    public int? WarrantyDays { get; init; }
    public bool AllowFraction { get; init; }
    public List<string>? Tags { get; init; }
    public bool Active { get; init; } = true;
}
