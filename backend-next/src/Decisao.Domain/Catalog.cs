using System.Text.Json.Serialization;

namespace Decisao.Domain.Commercial;

// Only concrete types are registered with EF. The wire contract never binds ownership or audit metadata.
public abstract class CatalogRow : ICompanyRow
{
    [JsonIgnore] public Guid TenantId { get; set; }
    [JsonIgnore] public Guid CompanyId { get; set; }
    [JsonIgnore] public bool Deleted { get; set; }
    [JsonIgnore] public string? CreateHash { get; set; }
    [JsonIgnore] public uint Version { get; set; }
    public Guid Id { get; set; }
}

public sealed class Unit : CatalogRow
{
    public string Code { get; set; } = "";
    public string Description { get; set; } = "";
    public int Decimals { get; set; }
}

public sealed class Category : CatalogRow
{
    public Guid? ParentId { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string? Description { get; set; }
    public int SortOrder { get; set; }
    public bool Active { get; set; } = true;
    public string? ImageUrl => null;
    public string? ImageThumbUrl => null;
}

public sealed record BrandModel(Guid Id, string Name);
public sealed class Brand : CatalogRow
{
    public string Name { get; set; } = "";
    public BrandModel[] Models { get; set; } = [];
}

public sealed class Color : CatalogRow
{
    public string Name { get; set; } = "";
    public string? Rgb { get; set; }
}

public sealed class Size : CatalogRow
{
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
}

public sealed class Product : CatalogRow
{
    public string Kind { get; set; } = "product";
    public string Sku { get; set; } = "";
    public string? Barcode { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public Guid? CategoryId { get; set; }
    public Guid? BrandId { get; set; }
    public Guid UnitId { get; set; }
    public decimal? CostPrice { get; set; }
    public decimal AverageCost { get; private set; }
    public decimal SalePrice { get; set; }
    public decimal? PromoPrice { get; set; }
    public DateTime? PromoStartsAt { get; set; }
    public DateTime? PromoEndsAt { get; set; }
    public decimal? MarkupPercent { get; set; }
    public bool ControlsStock { get; set; } = true;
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
    public string[] Tags { get; set; } = [];
    public bool Active { get; set; } = true;
    public string? ImageUrl => null;
    public string? ImageThumbUrl => null;
}

public sealed class Variant : CatalogRow
{
    public Guid ProductId { get; set; }
    public string Sku { get; set; } = "";
    public Guid? SizeId { get; set; }
    public Guid? ColorId { get; set; }
    public decimal SalePrice { get; set; }
    public bool IsDefault { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class Package : CatalogRow
{
    public Guid VariantId { get; set; }
    public Guid UnitId { get; set; }
    public decimal Factor { get; set; } = 1;
    public bool IsBase { get; set; }
    public bool Purchase { get; set; } = true;
    public bool Sale { get; set; } = true;
}

public sealed class Barcode : CatalogRow
{
    public Guid PackageId { get; set; }
    public string Code { get; set; } = "";
    public bool Primary { get; set; }
}

public sealed class PriceList : CatalogRow
{
    public string Name { get; set; } = "";
    public bool Active { get; set; } = true;
}

public sealed class Price : CatalogRow
{
    public Guid PriceListId { get; set; }
    public Guid PackageId { get; set; }
    public Guid? StoreId { get; set; }
    public decimal MinQuantity { get; set; } = 1;
    public decimal? Amount { get; set; }
    public decimal? DiscountPercent { get; set; }
    public DateTime? StartsAt { get; set; }
    public DateTime? EndsAt { get; set; }
}

public sealed record Address(Guid Id, string? Kind, string? ZipCode, string Street, string? Number,
    string? Complement, string? District, string City, string? CityIbgeCode, string State, string? Country, bool IsDefault);
public sealed record Contact(Guid Id, string Name, string? Role, string? Email, string? Phone, string? Notes);
public sealed class Partner : CatalogRow
{
    public string? Code { get; set; }
    public string PersonType { get; set; } = "";
    public string? Document { get; set; }
    public string Name { get; set; } = "";
    public string? TradeName { get; set; }
    public string? StateRegistration { get; set; }
    public string IeIndicator { get; set; } = "non_contributor";
    public string? MunicipalRegistration { get; set; }
    public DateOnly? BirthDate { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Mobile { get; set; }
    public string? Whatsapp { get; set; }
    public bool IsCustomer { get; set; } = true;
    public bool IsSupplier { get; set; }
    public decimal CreditLimit { get; set; }
    public Guid? DefaultPaymentTermId { get; set; }
    public string? Notes { get; set; }
    public string[] Tags { get; set; } = [];
    public bool Active { get; set; } = true;
    public Address[] Addresses { get; set; } = [];
    public Contact[] Contacts { get; set; } = [];
}

// Captured at checkout. Updating a catalog record cannot rewrite a sold line.
public sealed record LineSnapshot(Guid ProductId, Guid VariantId, Guid PackageId, Guid StoreId,
    string Name, string Sku, string? Barcode, string Unit, decimal Factor, decimal Quantity,
    decimal BaseQuantity, decimal UnitPrice, decimal Total, Guid? PriceId, DateTime QuotedAt);
