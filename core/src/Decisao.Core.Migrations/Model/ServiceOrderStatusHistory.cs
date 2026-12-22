using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ServiceOrderStatusHistory(ModelBuilder model)
    {
        var table = model.Entity("service_order_status_history");
        table.ToTable("service_order_status_history");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<Guid>("service_order_id").HasColumnType("uuid").IsRequired();
        table.Property<string?>("from_status").HasColumnType("character varying(20)");
        table.Property<string>("to_status").HasColumnType("character varying(20)").IsRequired();
        table.Property<string?>("notes").HasColumnType("character varying(1000)");
        table.Property<DateTimeOffset>("changed_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("company_uuid", "id").HasName("pk_service_order_status_history");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "service_order_id", "changed_at" }, "ix_service_order_status_history_service_order_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_service_order_status_history_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_service_order_status_history_tenant_company");
    }
}
