using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockTransferItem(ModelBuilder model)
    {
        var table = model.Entity("stock_transfer_item");
        table.ToTable("stock_transfer_item");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("transfer_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("tenant_id", "id").HasName("pk_stock_transfer_item");
        table.Property<string>("lots").HasColumnType("jsonb").IsRequired().HasDefaultValueSql("('[]')");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "product_id" }, "ix_stock_transfer_item_tenant_id_product_id");
        table.HasIndex(new[] { "tenant_id", "transfer_id" }, "ix_stock_transfer_item_transfer_id");
    }
}
