using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void BrandModel(ModelBuilder model)
    {
        var table = model.Entity("brand_model");
        table.ToTable("brand_model");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("brand_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.Property<long>("position").HasColumnType("bigint").UseIdentityAlwaysColumn();
        table.HasKey("tenant_id", "id").HasName("pk_brand_model");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "brand_id" }, "ix_brand_model_brand_id");
        table.HasIndex(new[] { "tenant_id", "name", "brand_id" }, "uq_brand_model_name_brand_id").IsUnique().HasFilter("deleted_at IS NULL");
    }
}
