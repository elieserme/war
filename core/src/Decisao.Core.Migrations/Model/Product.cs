using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Product(ModelBuilder model)
    {
        var table = model.Entity("product");
        table.ToTable("product");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("kind").HasColumnType("character varying(20)").IsRequired();
        table.Property<string>("sku").HasColumnType("character varying(60)").IsRequired();
        table.Property<string?>("barcode").HasColumnType("character varying(14)");
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("description").HasColumnType("character varying(5000)");
        table.Property<Guid?>("category_id").HasColumnType("uuid");
        table.Property<Guid?>("brand_id").HasColumnType("uuid");
        table.Property<Guid>("unit_id").HasColumnType("uuid").IsRequired();
        table.Property<string?>("image_path").HasColumnType("character varying(500)");
        table.Property<decimal>("cost_price").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("average_cost").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("sale_price").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal?>("promo_price").HasColumnType("numeric(15,2)");
        table.Property<DateTimeOffset?>("promo_starts_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("promo_ends_at").HasColumnType("timestamp with time zone");
        table.Property<decimal?>("markup_percent").HasColumnType("numeric(7,4)");
        table.Property<bool>("controls_stock").HasColumnType("boolean").IsRequired();
        table.Property<decimal>("min_stock").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal?>("max_stock").HasColumnType("numeric(15,4)");
        table.Property<decimal?>("weight_kg").HasColumnType("numeric(15,4)");
        table.Property<decimal?>("width_cm").HasColumnType("numeric(10,2)");
        table.Property<decimal?>("height_cm").HasColumnType("numeric(10,2)");
        table.Property<decimal?>("depth_cm").HasColumnType("numeric(10,2)");
        table.Property<string?>("location").HasColumnType("character varying(100)");
        table.Property<string?>("ncm").HasColumnType("character varying(8)");
        table.Property<string?>("cest").HasColumnType("character varying(7)");
        table.Property<string?>("cfop_default").HasColumnType("character varying(4)");
        table.Property<short>("origin").HasColumnType("smallint").IsRequired();
        table.Property<string?>("cst_csosn").HasColumnType("character varying(4)");
        table.Property<string?>("service_code").HasColumnType("character varying(10)");
        table.Property<int?>("warranty_days").HasColumnType("integer");
        table.Property<bool>("allow_fraction").HasColumnType("boolean").IsRequired();
        table.Property<string[]>("tags").HasColumnType("text[]").IsRequired();
        table.Property<bool>("active").HasColumnType("boolean").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_product");
        table.ToTable(t => t.HasCheckConstraint("ck_product_kind", "(kind in ('product', 'service'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_product_origin", "(origin between 0 and 8)"));
        table.ToTable(t => t.HasCheckConstraint("ck_product_warranty_days", "(warranty_days >= 0)"));
        table.Property<string>("tracking").HasColumnType("character varying(10)").IsRequired().HasDefaultValueSql("'none'");
        table.ToTable(t => t.HasCheckConstraint("ck_product_tracking", "(tracking in ('none', 'serial', 'lot'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "category_id" }, "ix_product_category_id");
        table.HasIndex(new[] { "company_uuid", "name" }, "ix_product_name");
        table.HasIndex(new[] { "company_uuid", "brand_id" }, "ix_product_tenant_id_brand_id");
        table.HasIndex(new[] { "company_uuid", "unit_id" }, "ix_product_tenant_id_unit_id");
        table.HasIndex(new[] { "company_uuid", "barcode" }, "uq_product_barcode").IsUnique().HasFilter("deleted_at IS NULL");
        table.HasIndex(new[] { "company_uuid", "sku" }, "uq_product_sku").IsUnique().HasFilter("deleted_at IS NULL");
        table.HasIndex(new[] { "company_uuid", "updated_at", "id" }, "ix_product_sync");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_product_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_product_tenant_company");
    }
}
