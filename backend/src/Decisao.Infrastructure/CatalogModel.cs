using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal sealed record PartnerCatalog(Guid TenantId, Guid CompanyId, Guid CatalogId) : ICompanyRow;

internal sealed class SyncDevice : ICompanyRow
{
    public Guid TenantId { get; init; }
    public Guid CompanyId { get; init; }
    public Guid UserId { get; init; }
    public Guid Id { get; init; }
    public int Number { get; init; }
    public required string Platform { get; init; }
    public string? Name { get; set; }
    public string? AppVersion { get; set; }
    public string? ProtectedPushToken { get; set; }
    public int Pending { get; set; }
    public DateTime CreatedAt { get; init; }
    public DateTime LastSeenAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

internal sealed class CatalogChange : ICompanyRow
{
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; set; }
    public long Position { get; set; }
    public Guid RecordId { get; set; }
    public Guid? StoreId { get; set; }
    public required string Entity { get; set; }
    public string? Payload { get; set; }
}

internal static class CatalogModel
{
    /// <summary>Maps catalog entities and their company-scoped relationships.</summary>
    internal static void Configure(ModelBuilder model)
    {
        // Applies shared keys and scope conventions to a catalog table.
        EntityTypeBuilder<T> Row<T>(string table) where T : CatalogRow
        {
            var b = model.Entity<T>();
            b.ToTable(table, "catalog");
            b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Version).IsRowVersion();
            b.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId })
                .OnDelete(DeleteBehavior.Restrict);
            return b;
        }
        // Defines a catalog relationship without crossing the parent scope.
        void Reference<T, TParent>(EntityTypeBuilder<T> child, string name)
            where T : CatalogRow where TParent : class =>
            child.HasOne<TParent>().WithMany().HasForeignKey("TenantId", "CompanyId", name)
                .OnDelete(DeleteBehavior.Restrict);

        Row<PaymentMethod>("payment_method");
        Row<ServiceOrderQuestion>("service_order_question");
        Row<ContractTemplate>("contract_template").HasIndex(x => new { x.TenantId, x.CompanyId, x.Kind }).IsUnique().HasFilter("NOT deleted");
        Json(Row<PaymentTerm>("payment_term").Property(x => x.Installments));
        Reference<Partner, PaymentTerm>(model.Entity<Partner>(), nameof(Partner.DefaultPaymentTermId));
        var units = Row<Unit>("unit");
        units.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        units.ToTable(t => t.HasCheckConstraint("ck_unit_scale", "decimals BETWEEN 0 AND 4"));
        var categories = Row<Category>("category");
        Reference<Category, Category>(categories, nameof(Category.ParentId));
        categories.HasIndex(x => new { x.TenantId, x.CompanyId, x.Slug }).IsUnique();
        var brands = Row<Brand>("brand");
        brands.HasIndex(x => new { x.TenantId, x.CompanyId, x.Name }).IsUnique();
        Json(brands.Property(x => x.Models));
        Row<Color>("color").HasIndex(x => new { x.TenantId, x.CompanyId, x.Name }).IsUnique();
        Row<Size>("size").HasIndex(x => new { x.TenantId, x.CompanyId, x.Name }).IsUnique();

        var products = Row<Product>("product");
        Reference<Product, Category>(products, nameof(Product.CategoryId));
        Reference<Product, Brand>(products, nameof(Product.BrandId));
        Reference<Product, Unit>(products, nameof(Product.UnitId));
        products.HasIndex(x => new { x.TenantId, x.CompanyId, x.Name });
        products.HasIndex(x => new { x.TenantId, x.CompanyId, x.Sku }).IsUnique();
        products.ToTable(t => t.HasCheckConstraint("ck_product_price", "sale_price >= 0 AND cost_price >= 0"));

        var variants = Row<Variant>("product_variant");
        Reference<Variant, Product>(variants, nameof(Variant.ProductId));
        Reference<Variant, Color>(variants, nameof(Variant.ColorId));
        Reference<Variant, Size>(variants, nameof(Variant.SizeId));
        variants.HasIndex(x => new { x.TenantId, x.CompanyId, x.Sku }).IsUnique();
        variants.HasIndex(x => new { x.TenantId, x.CompanyId, x.ProductId, x.ColorId, x.SizeId })
            .IsUnique().AreNullsDistinct(false);
        variants.ToTable(t => t.HasCheckConstraint("ck_variant_default",
            "is_default = (color_id IS NULL AND size_id IS NULL) AND sale_price >= 0"));

        var packages = Row<Package>("product_package");
        Reference<Package, Variant>(packages, nameof(Package.VariantId));
        Reference<Package, Unit>(packages, nameof(Package.UnitId));
        packages.HasIndex(x => new { x.TenantId, x.CompanyId, x.VariantId, x.UnitId }).IsUnique();
        packages.HasIndex(x => new { x.TenantId, x.CompanyId, x.VariantId }).IsUnique().HasFilter("is_base");
        packages.ToTable(t => t.HasCheckConstraint("ck_package_factor", "factor > 0 AND (NOT is_base OR factor = 1)"));
        var codes = Row<Barcode>("product_barcode");
        Reference<Barcode, Package>(codes, nameof(Barcode.PackageId));
        codes.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        codes.HasIndex(x => new { x.TenantId, x.CompanyId, x.PackageId }).IsUnique().HasFilter("\"primary\"");

        Row<PriceList>("price_list").HasIndex(x => new { x.TenantId, x.CompanyId, x.Name }).IsUnique();
        var prices = Row<Price>("price");
        Reference<Price, PriceList>(prices, nameof(Price.PriceListId));
        Reference<Price, Package>(prices, nameof(Price.PackageId));
        Reference<Price, Store>(prices, nameof(Price.StoreId));
        prices.HasIndex(x => new { x.TenantId, x.CompanyId, x.PackageId, x.PriceListId, x.StoreId, x.MinQuantity });
        prices.ToTable(t => t.HasCheckConstraint("ck_price_rule", """
            (amount IS NULL) <> (discount_percent IS NULL) AND amount >= 0 AND
            discount_percent BETWEEN 0 AND 100 AND min_quantity > 0 AND starts_at < ends_at
            """));

        var membership = model.Entity<PartnerCatalog>();
        membership.ToTable("partner_catalog", "catalog");
        membership.HasKey(x => new { x.TenantId, x.CompanyId });
        membership.HasIndex(x => new { x.TenantId, x.CatalogId });
        membership.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId })
            .OnDelete(DeleteBehavior.Restrict);

        var partners = Row<Partner>("partner");
        partners.HasIndex(x => new { x.TenantId, x.CompanyId, x.Document }).IsUnique();
        partners.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        partners.HasIndex(x => new { x.TenantId, x.CompanyId, x.Name });
        Json(partners.Property(x => x.Addresses));
        Json(partners.Property(x => x.Contacts));
        var device = model.Entity<SyncDevice>();
        device.ToTable("sync_device", "catalog", t => t.HasCheckConstraint("ck_sync_device",
            "number > 0 AND pending >= 0 AND platform IN ('android','ios','windows')"));
        device.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        device.HasIndex(x => new { x.TenantId, x.CompanyId, x.Number }).IsUnique();
        device.HasOne<CompanyUser>().WithMany().HasForeignKey(x => new { x.UserId, x.TenantId, x.CompanyId })
            .OnDelete(DeleteBehavior.Restrict);
        device.Property(x => x.Name).HasMaxLength(100);
        device.Property(x => x.AppVersion).HasMaxLength(50);
        var feed = model.Entity<CatalogChange>();
        feed.ToTable("change", "catalog");
        feed.HasKey(x => new { x.TenantId, x.CompanyId, x.Position });
        feed.Property(x => x.Position).UseIdentityByDefaultColumn().ValueGeneratedOnAdd();
        feed.Property(x => x.Payload).HasColumnType("jsonb");
        feed.HasIndex(x => new { x.TenantId, x.CompanyId, x.Entity, x.RecordId, x.Position });
        feed.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId })
            .OnDelete(DeleteBehavior.Restrict);
        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "catalog"))
            foreach (var p in entity.GetProperties().Where(p => p.Name != "Version"))
            {
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
                if ((Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) != typeof(decimal)) continue;
                p.SetPrecision(18);
                p.SetScale(Scales.Digits(p.Name));
            }
    }

    /// <summary>Stores the array in a JSON column.</summary>
    private static void Json<T>(PropertyBuilder<T[]> property) => property.HasColumnType("jsonb")
        .HasConversion(a => JsonSerializer.Serialize(a, JsonSerializerOptions.Default),
            s => JsonSerializer.Deserialize<T[]>(s, JsonSerializerOptions.Default)!)
        .Metadata.SetValueComparer(new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<T[]>(
            (a,b) => a!.SequenceEqual(b!), a => a.Length, a => a.ToArray()));
}

internal static class Scales
{
    /// <summary>Selects decimal scale according to the catalog field.</summary>
    internal static int Digits(string field) => field is "CostPrice" or "AverageCost" or "MinStock" or "MaxStock"
        or "WeightKg" or "MarkupPercent" or "Factor" or "MinQuantity" or "DiscountPercent" or "Quantity" or "BaseQuantity" ? 4 : 2;
}
