using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Decisao.Api.Core;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Registers;

public sealed class Store : TenantModel
{
    private string? name;
    private string? cnpj;

    // Names are kept and answered in upper case (02 §7.1)
    [NotBlank, Size(max: 255)]
    public string? Name { get => name; set => name = value?.ToUpperInvariant(); }

    // Optional; checked by the resource and kept without punctuation
    public string? Cnpj { get => cnpj; set => cnpj = string.IsNullOrWhiteSpace(value) ? null : Documents.NormalizeCnpj(value); }
}

// Unit of measure of the products (03 §5)
public sealed class Unit : TenantModel
{
    private string? code;

    // 'UN', 'KG': kept in upper case
    [NotBlank, Size(max: 10)]
    public string? Code { get => code; set => code = value?.Trim().ToUpperInvariant(); }

    [NotBlank, Size(max: 255)]
    public string? Description { get; set; }

    // Decimal places of the quantities in this unit
    [Min(0), Max(4)]
    public short Decimals { get; set; }
}

public sealed class Brand : TenantModel
{
    private string? name;

    [NotBlank, Size(max: 255)]
    public string? Name { get => name; set => name = value?.ToUpperInvariant(); }

    [Valid]
    public List<BrandModel> Models { get; set; } = [];
}

// A model of a brand, kept with it
public sealed class BrandModel : ChildModel
{
    private string? name;

    [NotBlank, Size(max: 255)]
    public string? Name { get => name; set => name = value?.ToUpperInvariant(); }
}

public sealed class Color : TenantModel
{
    private string? name;

    [NotBlank, Size(max: 255)]
    public string? Name { get => name; set => name = value?.ToUpperInvariant(); }

    // #rgb, #rrggbb or #rrggbbaa, as the admin's color input sends it
    [Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})")]
    public string? Rgb { get; set; }
}

// Product category, in a tree of at most 3 levels, with an image (03 §5)
public sealed partial class ProductCategory : TenantModel
{
    public Guid? ParentId { get; set; }

    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    // From the name when not given: 'Peças e Acessórios' -> 'pecas-e-acessorios'
    [Size(max: 255), Pattern("[a-z0-9]+(-[a-z0-9]+)*", Message = "Use letras minúsculas, números e hífens.")]
    public string? Slug { get; set; }

    [Size(max: 5000)]
    public string? Description { get; set; }

    // Set by PUT/DELETE /{id}/image
    [Hidden]
    public string? ImagePath { get; set; }

    public int SortOrder { get; set; }

    public bool Active { get; set; } = true;

    public string? ImageUrl => Images.UrlOf(ImagePath);

    public string? ImageThumbUrl => Images.ThumbnailUrlOf(ImagePath);

    public static string SlugOf(string? text)
    {
        var plain = new StringBuilder();
        foreach (var c in (text ?? "").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                    or UnicodeCategory.EnclosingMark))
            {
                plain.Append(c);
            }
        }
        var slug = NotSlug().Replace(plain.ToString().ToLowerInvariant(), "-");
        return Edges().Replace(slug, "");
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    [GeneratedRegex("(^-|-$)")]
    private static partial Regex Edges();
}

// How a sale is paid (03 §8)
public sealed class PaymentMethod : TenantModel
{
    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    [NotNull, Pattern("cash|pix|debit_card|credit_card|bank_slip|bank_transfer|store_credit|voucher|other")]
    public string? Kind { get; set; }

    // Account where the money goes
    public Guid? FinancialAccountId { get; set; }

    // Fee of the card operator
    [DecimalMin("0"), DecimalMax("100"), Digits(3, 4), Precision(7, 4)]
    public decimal FeePercent { get; set; }

    // D+N
    [Min(0), Max(365)]
    public int DaysToSettle { get; set; }

    [Min(1), Max(48)]
    public short MaxInstallments { get; set; } = 1;

    // Store credit and bank slip: the sale leaves an open receivable
    public bool GeneratesReceivable { get; set; }

    // Cash: the payment may be larger, with change
    public bool AllowsChange { get; set; }

    public bool AvailableInPos { get; set; } = true;

    public int SortOrder { get; set; }

    public bool Active { get; set; } = true;
}

// Payment term: installments due some days after the date, whose percents add to 100 (03 §8)
public sealed class PaymentTerm : TenantModel
{
    public sealed class Installment
    {
        [NotNull, Min(0), Max(3650)]
        public int? Days { get; set; }

        [NotNull, DecimalMin("0", false), DecimalMax("100"), Digits(3, 4)]
        public decimal? Percent { get; set; }
    }

    // '30/60/90'
    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    [NotEmpty, Size(max: 48), Valid, Jsonb]
    public List<Installment> Installments { get; set; } = [];

    public bool Active { get; set; } = true;
}

/// <summary>
/// Customer and/or supplier, person (CPF) or company (CNPJ), with its addresses and
/// contacts (03 §4). The document is optional, unique and kept without punctuation.
/// </summary>
public sealed class Partner : TenantModel
{
    private string? document;
    private string? email;
    private List<string> tags = [];

    [Size(max: 50)]
    public string? Code { get; set; }

    // individual = PF (CPF), company = PJ (CNPJ)
    [NotNull, Pattern("individual|company")]
    public string? PersonType { get; set; }

    public string? Document { get => document; set => document = Documents.Digits(value); }

    // Name or legal name
    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    [Size(max: 255)]
    public string? TradeName { get; set; }

    [Size(max: 30)]
    public string? StateRegistration { get; set; }

    [NotNull, Pattern("contributor|exempt|non_contributor")]
    public string? IeIndicator { get; set; } = "non_contributor";

    [Size(max: 30)]
    public string? MunicipalRegistration { get; set; }

    [Past]
    public DateOnly? BirthDate { get; set; }

    [Email, Size(max: 255)]
    public string? Email { get => email; set => email = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant(); }

    [Size(max: 20)]
    public string? Phone { get; set; }

    [Size(max: 20)]
    public string? Mobile { get; set; }

    [Size(max: 20)]
    public string? Whatsapp { get; set; }

    public bool IsCustomer { get; set; } = true;

    public bool IsSupplier { get; set; }

    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal CreditLimit { get; set; }

    public Guid? DefaultPaymentTermId { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }

    [Elements(NotBlank = true, MaxLength = 50)]
    public List<string> Tags { get => tags; set => tags = value ?? []; }

    public bool Active { get; set; } = true;

    // Items without id are created, missing ones are deleted (04 §5)
    [Size(max: 50), Valid]
    public List<PartnerAddress> Addresses { get; set; } = [];

    [Size(max: 50), Valid]
    public List<PartnerContact> Contacts { get; set; } = [];
}

// An address of a partner, kept with it (03 §4)
public sealed class PartnerAddress : ChildModel
{
    private string? zipCode;
    private string? state;

    [NotNull, Pattern("main|billing|shipping|other")]
    public string? Kind { get; set; } = "main";

    [Pattern("[0-9]{8}", Message = "CEP deve ter 8 dígitos.")]
    public string? ZipCode { get => zipCode; set => zipCode = Documents.Digits(value); }

    [NotBlank, Size(max: 255)]
    public string? Street { get; set; }

    [Size(max: 20)]
    public string? Number { get; set; }

    [Size(max: 255)]
    public string? Complement { get; set; }

    [Size(max: 255)]
    public string? District { get; set; }

    [NotBlank, Size(max: 255)]
    public string? City { get; set; }

    [Pattern("[0-9]{7}")]
    public string? CityIbgeCode { get; set; }

    [NotNull, Pattern("AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO", Message = "UF inválida.")]
    public string? State { get => state; set => state = value?.Trim().ToUpperInvariant(); }

    [NotNull, Pattern("[A-Z]{2}")]
    public string? Country { get; set; } = "BR";

    public bool IsDefault { get; set; }
}

// A contact person of a partner, kept with it (03 §4)
public sealed class PartnerContact : ChildModel
{
    private string? email;

    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    [Size(max: 255)]
    public string? Role { get; set; }

    [Email, Size(max: 255)]
    public string? Email { get => email; set => email = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant(); }

    [Size(max: 20)]
    public string? Phone { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }
}

/// <summary>
/// Product or service of the catalog (03 §5), with its main image; the gallery is
/// ProductImage. costPrice and averageCost are answered only with products.view_cost.
/// </summary>
public sealed class Product : TenantModel
{
    private string? sku;
    private string? barcode;
    private List<string> tags = [];

    [NotNull, Pattern("product|service")]
    public string? Kind { get; set; } = "product";

    // Internal code, kept in upper case
    [NotBlank, Size(max: 60)]
    public string? Sku { get => sku; set => sku = value?.Trim().ToUpperInvariant(); }

    // GTIN/EAN with 8, 12, 13 or 14 digits
    public string? Barcode { get => barcode; set => barcode = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); }

    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    [Size(max: 5000)]
    public string? Description { get; set; }

    public Guid? CategoryId { get; set; }

    public Guid? BrandId { get; set; }

    [NotNull]
    public Guid? UnitId { get; set; }

    // Set by PUT/DELETE /{id}/image
    [Hidden]
    public string? ImagePath { get; set; }

    // Last purchase cost; null in the answer without products.view_cost
    [DecimalMin("0"), Digits(11, 4), Precision(15, 4)]
    public decimal? CostPrice { get; set; } = 0m;

    // Kept by the stock: read only
    [ReadOnlyApi, Precision(15, 4)]
    public decimal? AverageCost { get; set; } = 0m;

    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal SalePrice { get; set; }

    [DecimalMin("0"), Digits(13, 2), Precision(15, 2)]
    public decimal? PromoPrice { get; set; }

    public DateTimeOffset? PromoStartsAt { get; set; }

    public DateTimeOffset? PromoEndsAt { get; set; }

    [Digits(3, 4), Precision(7, 4)]
    public decimal? MarkupPercent { get; set; }

    // Services never control stock
    public bool ControlsStock { get; set; } = true;

    [DecimalMin("0"), Digits(11, 4), Precision(15, 4)]
    public decimal MinStock { get; set; }

    [DecimalMin("0"), Digits(11, 4), Precision(15, 4)]
    public decimal? MaxStock { get; set; }

    [DecimalMin("0"), Digits(11, 4), Precision(15, 4)]
    public decimal? WeightKg { get; set; }

    [DecimalMin("0"), Digits(8, 2), Precision(10, 2)]
    public decimal? WidthCm { get; set; }

    [DecimalMin("0"), Digits(8, 2), Precision(10, 2)]
    public decimal? HeightCm { get; set; }

    [DecimalMin("0"), Digits(8, 2), Precision(10, 2)]
    public decimal? DepthCm { get; set; }

    // Shelf or aisle
    [Size(max: 100)]
    public string? Location { get; set; }

    // Tax data, for NF-e/NFC-e/NFS-e later
    [Pattern("[0-9]{8}")]
    public string? Ncm { get; set; }

    [Pattern("[0-9]{7}")]
    public string? Cest { get; set; }

    [Pattern("[0-9]{4}")]
    public string? CfopDefault { get; set; }

    [Min(0), Max(8)]
    public short Origin { get; set; }

    [Size(max: 4)]
    public string? CstCsosn { get; set; }

    // LC 116 code of a service
    [Size(max: 10)]
    public string? ServiceCode { get; set; }

    [Min(0)]
    public int? WarrantyDays { get; set; }

    public bool AllowFraction { get; set; }

    [Elements(NotBlank = true, MaxLength = 50)]
    public List<string> Tags { get => tags; set => tags = value ?? []; }

    public bool Active { get; set; } = true;

    public string? ImageUrl => Images.UrlOf(ImagePath);

    public string? ImageThumbUrl => Images.ThumbnailUrlOf(ImagePath);
}

// An image of the gallery of a product; the main image is Product.ImagePath (03 §5)
public sealed class ProductImage : TenantModel
{
    public Guid ProductId { get; set; }

    [Hidden]
    public string? Path { get; set; }

    [Size(max: 255)]
    public string? AltText { get; set; }

    public int SortOrder { get; set; }

    public string? Url => Images.UrlOf(Path);

    public string? ThumbUrl => Images.ThumbnailUrlOf(Path);
}

public static class RegistersSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<Store>(e => e.UniqueInTenant(nameof(Store.Name)));
        model.Entity<Unit>(e => e.UniqueInTenant(nameof(Unit.Code)));
        model.Entity<Brand>(e =>
        {
            e.UniqueInTenant(nameof(Brand.Name));
            e.Children(b => b.Models, "BrandId");
        });
        model.Entity<BrandModel>(e => e.UniqueInTenant(nameof(BrandModel.Name), "BrandId"));
        model.Entity<Color>(e => e.UniqueInTenant(nameof(Color.Name)));
        model.Entity<ProductCategory>(e =>
        {
            e.UniqueInTenant(nameof(ProductCategory.Slug));
            e.HasIndex(c => c.ParentId);
            e.References<ProductCategory, ProductCategory>(nameof(ProductCategory.ParentId));
        });
        model.Entity<PaymentMethod>(e => e.References<PaymentMethod, Finance.FinancialAccount>(nameof(PaymentMethod.FinancialAccountId)));
        model.Entity<PaymentTerm>();
        model.Entity<Partner>(e =>
        {
            e.UniqueInTenant(nameof(Partner.Document));
            e.HasIndex(p => p.Name);
            e.References<Partner, PaymentTerm>(nameof(Partner.DefaultPaymentTermId));
            e.Children(p => p.Addresses, "PartnerId");
            e.Children(p => p.Contacts, "PartnerId");
        });
        model.Entity<Product>(e =>
        {
            e.UniqueInTenant(nameof(Product.Sku));
            e.UniqueInTenant(nameof(Product.Barcode));
            e.HasIndex(p => p.Name);
            e.Property(p => p.CostPrice).IsRequired();
            e.Property(p => p.AverageCost).IsRequired();
            e.HasIndex(p => p.CategoryId);
            e.References<Product, ProductCategory>(nameof(Product.CategoryId));
            e.References<Product, Brand>(nameof(Product.BrandId));
            e.References<Product, Unit>(nameof(Product.UnitId));
        });
        model.Entity<ProductImage>(e =>
        {
            e.HasIndex(i => i.ProductId);
            e.References<ProductImage, Product>(nameof(ProductImage.ProductId));
        });
    }
}
