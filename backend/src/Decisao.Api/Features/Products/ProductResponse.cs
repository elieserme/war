using Decisao.Api.Common.Json;

namespace Decisao.Api.Features.Products;

/// <summary>A product as answered: costPrice and averageCost are null without products.view_cost</summary>
public sealed record ProductResponse(
    Guid Id, string Kind, string Sku, string? Barcode, string Name, string? Description, Guid? CategoryId, Guid? BrandId,
    Guid UnitId,
    [property: Scale(4)] decimal? CostPrice,
    [property: Scale(4)] decimal? AverageCost,
    [property: Scale(2)] decimal SalePrice,
    [property: Scale(2)] decimal? PromoPrice,
    DateTime? PromoStartsAt, DateTime? PromoEndsAt,
    [property: Scale(4)] decimal? MarkupPercent,
    bool ControlsStock,
    string Tracking,
    [property: Scale(4)] decimal MinStock,
    [property: Scale(4)] decimal? MaxStock,
    [property: Scale(4)] decimal? WeightKg,
    [property: Scale(2)] decimal? WidthCm,
    [property: Scale(2)] decimal? HeightCm,
    [property: Scale(2)] decimal? DepthCm,
    string? Location, string? Ncm, string? Cest, string? CfopDefault, short Origin, string? CstCsosn, string? ServiceCode,
    int? WarrantyDays, bool AllowFraction, IReadOnlyList<string> Tags, bool Active, string? ImageUrl, string? ImageThumbUrl);

/// <summary>A product as the history keeps it (with the key of its image and the costs)</summary>
public sealed record ProductSnapshot(
    Guid Id, string Kind, string Sku, string? Barcode, string Name, string? Description, Guid? CategoryId, Guid? BrandId,
    Guid UnitId, string? ImagePath,
    [property: Scale(4)] decimal CostPrice,
    [property: Scale(4)] decimal AverageCost,
    [property: Scale(2)] decimal SalePrice,
    [property: Scale(2)] decimal? PromoPrice,
    DateTime? PromoStartsAt, DateTime? PromoEndsAt,
    [property: Scale(4)] decimal? MarkupPercent,
    bool ControlsStock,
    string Tracking,
    [property: Scale(4)] decimal MinStock,
    [property: Scale(4)] decimal? MaxStock,
    [property: Scale(4)] decimal? WeightKg,
    [property: Scale(2)] decimal? WidthCm,
    [property: Scale(2)] decimal? HeightCm,
    [property: Scale(2)] decimal? DepthCm,
    string? Location, string? Ncm, string? Cest, string? CfopDefault, short Origin, string? CstCsosn, string? ServiceCode,
    int? WarrantyDays, bool AllowFraction, IReadOnlyList<string> Tags, bool Active);
