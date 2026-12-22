using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockLotBalance(ModelBuilder model)
    {
        var table = model.Entity("stock_lot_balance");
        table.ToTable("stock_lot_balance");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("lot_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<DateTimeOffset>("updated_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("company_uuid", "id").HasName("pk_stock_lot_balance");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "product_id", "warehouse_id" }, "ix_stock_lot_balance_product_id_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "warehouse_id" }, "ix_stock_lot_balance_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "lot_id", "warehouse_id" }, "uq_stock_lot_balance_lot_id_warehouse_id").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_stock_lot_balance_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_stock_lot_balance_tenant_company");
    }
}
