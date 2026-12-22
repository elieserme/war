using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ProductCategory(ModelBuilder model)
    {
        var table = model.Entity("product_category");
        table.ToTable("product_category");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid?>("parent_id").HasColumnType("uuid");
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("slug").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("description").HasColumnType("character varying(5000)");
        table.Property<string?>("image_path").HasColumnType("character varying(500)");
        table.Property<int>("sort_order").HasColumnType("integer").IsRequired();
        table.Property<bool>("active").HasColumnType("boolean").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_product_category");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "parent_id" }, "ix_product_category_parent_id");
        table.HasIndex(new[] { "company_uuid", "slug" }, "uq_product_category_slug").IsUnique().HasFilter("deleted_at IS NULL");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_product_category_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_product_category_tenant_company");
    }
}
