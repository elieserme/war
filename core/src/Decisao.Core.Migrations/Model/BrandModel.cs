using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void BrandModel(ModelBuilder model)
    {
        var table = model.Entity("brand_model");
        table.ToTable("brand_model");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("brand_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.Property<long>("position").HasColumnType("bigint").UseIdentityAlwaysColumn();
        table.HasKey("company_uuid", "id").HasName("pk_brand_model");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "brand_id" }, "ix_brand_model_brand_id");
        table.HasIndex(new[] { "company_uuid", "name", "brand_id" }, "uq_brand_model_name_brand_id").IsUnique().HasFilter("deleted_at IS NULL");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_brand_model_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_brand_model_tenant_company");
    }
}
