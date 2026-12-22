using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockBalance(ModelBuilder model)
    {
        var table = model.Entity("stock_balance");
        table.ToTable("stock_balance");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("reserved_quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("average_cost").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<DateTimeOffset?>("last_movement_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset>("updated_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("tenant_id", "id").HasName("pk_stock_balance");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "warehouse_id" }, "ix_stock_balance_warehouse_id");
        table.HasIndex(new[] { "tenant_id", "product_id", "warehouse_id" }, "uq_stock_balance_product_id_warehouse_id").IsUnique();
        table.HasIndex(new[] { "tenant_id", "updated_at", "id" }, "ix_stock_balance_sync");
    }
}
