using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockBalance(ModelBuilder model)
    {
        var table = model.Entity("stock_balance");
        table.ToTable("stock_balance");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("reserved_quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("average_cost").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<DateTimeOffset?>("last_movement_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset>("updated_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("company_uuid", "id").HasName("pk_stock_balance");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "warehouse_id" }, "ix_stock_balance_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "product_id", "warehouse_id" }, "uq_stock_balance_product_id_warehouse_id").IsUnique();
        table.HasIndex(new[] { "company_uuid", "updated_at", "id" }, "ix_stock_balance_sync");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_stock_balance_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_stock_balance_tenant_company");
    }
}
