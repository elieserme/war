using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Store(ModelBuilder model)
    {
        var table = model.Entity("store");
        table.ToTable("store");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("cnpj").HasColumnType("character varying(14)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("tenant_id", "id").HasName("pk_store");
        table.Property<string?>("city").HasColumnType("character varying(255)");
        table.Property<string?>("city_ibge_code").HasColumnType("character varying(7)");
        table.Property<string?>("complement").HasColumnType("character varying(255)");
        table.Property<string?>("district").HasColumnType("character varying(255)");
        table.Property<string?>("email").HasColumnType("character varying(255)");
        table.Property<string?>("image_path").HasColumnType("character varying(500)");
        table.Property<bool>("is_headquarters").HasColumnType("boolean").IsRequired().HasDefaultValueSql("FALSE");
        table.Property<string?>("number").HasColumnType("character varying(20)");
        table.Property<string?>("opening_hours").HasColumnType("character varying(500)");
        table.Property<string?>("phone").HasColumnType("character varying(20)");
        table.Property<string?>("state").HasColumnType("character varying(2)");
        table.Property<string?>("state_registration").HasColumnType("character varying(30)");
        table.Property<string?>("street").HasColumnType("character varying(255)");
        table.Property<string?>("zip_code").HasColumnType("character varying(8)");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "name" }, "uq_store_name").IsUnique().HasFilter("deleted_at IS NULL");
        table.HasIndex(new[] { "tenant_id" }, "uq_store_headquarters").IsUnique().HasFilter("is_headquarters AND deleted_at IS NULL");
    }
}
