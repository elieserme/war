using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockMovement(ModelBuilder model)
    {
        var table = model.Entity("stock_movement");
        table.ToTable("stock_movement");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("direction").HasColumnType("character varying(3)").IsRequired();
        table.Property<string>("reason").HasColumnType("character varying(30)").IsRequired();
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("unit_cost").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("total_cost").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("balance_after").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("average_cost_after").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<string?>("source_type").HasColumnType("character varying(30)");
        table.Property<Guid?>("source_id").HasColumnType("uuid");
        table.Property<Guid?>("reversal_of").HasColumnType("uuid");
        table.Property<string?>("notes").HasColumnType("text");
        table.Property<DateTimeOffset>("occurred_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("company_uuid", "id").HasName("pk_stock_movement");
        table.ToTable(t => t.HasCheckConstraint("ck_stock_movement_direction", "(direction in ('in', 'out'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_stock_movement_reason", "(reason in ( 'initial', 'purchase', 'sale', 'sale_return', 'service_order', 'service_order_return', 'adjustment', 'transfer_in', 'transfer_out', 'inventory', 'loss', 'internal_use', 'reversal'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "product_id", "occurred_at" }, "ix_stock_movement_product_id_occurred_at");
        table.HasIndex(new[] { "company_uuid", "reversal_of" }, "ix_stock_movement_reversal_of");
        table.HasIndex(new[] { "company_uuid", "source_type", "source_id" }, "ix_stock_movement_source");
        table.HasIndex(new[] { "company_uuid", "warehouse_id" }, "ix_stock_movement_tenant_id_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "occurred_at", "id" }, "ix_stock_movement_occurred_at").IsDescending(false, true, true);
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_stock_movement_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_stock_movement_tenant_company");
    }
}
