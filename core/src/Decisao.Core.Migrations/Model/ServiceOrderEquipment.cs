using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ServiceOrderEquipment(ModelBuilder model)
    {
        var table = model.Entity("service_order_equipment");
        table.ToTable("service_order_equipment");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("service_order_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("equipment_type").HasColumnType("character varying(100)").IsRequired();
        table.Property<string?>("brand").HasColumnType("character varying(100)");
        table.Property<string?>("model").HasColumnType("character varying(100)");
        table.Property<string?>("serial_number").HasColumnType("character varying(100)");
        table.Property<string?>("imei").HasColumnType("character varying(20)");
        table.Property<string?>("accessories").HasColumnType("character varying(1000)");
        table.Property<string?>("condition").HasColumnType("character varying(1000)");
        table.Property<string?>("password_hint").HasColumnType("character varying(255)");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_service_order_equipment");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "serial_number" }, "ix_service_order_equipment_serial_number");
        table.HasIndex(new[] { "company_uuid", "service_order_id" }, "ix_service_order_equipment_service_order_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_service_order_equipment_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_service_order_equipment_tenant_company");
    }
}
