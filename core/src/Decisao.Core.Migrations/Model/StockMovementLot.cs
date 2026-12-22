using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockMovementLot(ModelBuilder model)
    {
        var table = model.Entity("stock_movement_lot");
        table.ToTable("stock_movement_lot");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("movement_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("lot_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.HasKey("company_uuid", "id").HasName("pk_stock_movement_lot");
        table.ToTable(t => t.HasCheckConstraint("ck_stock_movement_lot_quantity", "(quantity > 0)"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "lot_id" }, "ix_stock_movement_lot_lot_id");
        table.HasIndex(new[] { "company_uuid", "movement_id" }, "ix_stock_movement_lot_movement_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_stock_movement_lot_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_stock_movement_lot_tenant_company");
    }
}
