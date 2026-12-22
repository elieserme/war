using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Warehouse(ModelBuilder model)
    {
        var table = model.Entity("warehouse");
        table.ToTable("warehouse");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("store_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(20)").IsRequired();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<bool>("is_default").HasColumnType("boolean").IsRequired();
        table.Property<bool>("allow_sale").HasColumnType("boolean").IsRequired();
        table.Property<bool>("active").HasColumnType("boolean").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_warehouse");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "code" }, "uq_warehouse_code").IsUnique().HasFilter("deleted_at IS NULL");
        table.HasIndex(new[] { "company_uuid", "store_id" }, "uq_warehouse_default").IsUnique().HasFilter("is_default AND deleted_at IS NULL");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_warehouse_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_warehouse_tenant_company");
    }
}
