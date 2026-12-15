// Generated from the Go API migrations (api/db/migrations); the shape of the table.

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

public sealed class Product : AuditedEntity
{
    public string Kind { get; set; } = "product";
    public string Sku { get; set; } = "";
    public string? Barcode { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid? BrandId { get; set; }
    public Guid UnitId { get; set; }
    public string? ImagePath { get; set; }
    public decimal CostPrice { get; set; }
    public decimal AverageCost { get; set; }
    public decimal SalePrice { get; set; }
    public decimal? PromoPrice { get; set; }
    public DateTime? PromoStartsAt { get; set; }
    public DateTime? PromoEndsAt { get; set; }
    public decimal? MarkupPercent { get; set; }
    public bool ControlsStock { get; set; } = true;

    /// <summary>none, serial or lot (04 §6.3)</summary>
    public string Tracking { get; set; } = "none";

    public decimal MinStock { get; set; }
    public decimal? MaxStock { get; set; }
    public decimal? WeightKg { get; set; }
    public decimal? WidthCm { get; set; }
    public decimal? HeightCm { get; set; }
    public decimal? DepthCm { get; set; }
    public string? Location { get; set; }
    public string? Ncm { get; set; }
    public string? Cest { get; set; }
    public string? CfopDefault { get; set; }
    public short Origin { get; set; }
    public string? CstCsosn { get; set; }
    public string? ServiceCode { get; set; }
    public int? WarrantyDays { get; set; }
    public bool AllowFraction { get; set; }
    public List<string> Tags { get; set; } = [];
    public bool Active { get; set; } = true;
}
