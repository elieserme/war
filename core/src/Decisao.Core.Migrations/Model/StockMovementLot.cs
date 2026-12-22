using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockMovementLot(ModelBuilder model)
    {
        var table = model.Entity("stock_movement_lot");
        table.ToTable("stock_movement_lot");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("movement_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("lot_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.HasKey("tenant_id", "id").HasName("pk_stock_movement_lot");
        table.ToTable(t => t.HasCheckConstraint("ck_stock_movement_lot_quantity", "(quantity > 0)"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "lot_id" }, "ix_stock_movement_lot_lot_id");
        table.HasIndex(new[] { "tenant_id", "movement_id" }, "ix_stock_movement_lot_movement_id");
    }
}
