using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockTransfer(ModelBuilder model)
    {
        var table = model.Entity("stock_transfer");
        table.ToTable("stock_transfer");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(20)").IsRequired();
        table.Property<Guid>("from_warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("to_warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<DateTimeOffset?>("completed_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_stock_transfer");
        table.ToTable(t => t.HasCheckConstraint("ck_stock_transfer_status", "(status in ('draft', 'in_transit', 'completed', 'cancelled'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "from_warehouse_id" }, "ix_stock_transfer_tenant_id_from_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "to_warehouse_id" }, "ix_stock_transfer_tenant_id_to_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "number" }, "uq_stock_transfer_number").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_stock_transfer_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_stock_transfer_tenant_company");
    }
}
