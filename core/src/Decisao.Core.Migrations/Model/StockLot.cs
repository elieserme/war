using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void StockLot(ModelBuilder model)
    {
        var table = model.Entity("stock_lot");
        table.ToTable("stock_lot");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("kind").HasColumnType("character varying(10)").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(60)").IsRequired();
        table.Property<DateOnly?>("expiration_date").HasColumnType("date");
        table.Property<DateOnly?>("manufacturing_date").HasColumnType("date");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset>("updated_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("company_uuid", "id").HasName("pk_stock_lot");
        table.ToTable(t => t.HasCheckConstraint("ck_stock_lot_kind", "(kind in ('serial', 'lot'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "code" }, "ix_stock_lot_code");
        table.HasIndex(new[] { "company_uuid", "expiration_date" }, "ix_stock_lot_expiration_date");
        table.HasIndex(new[] { "company_uuid", "product_id", "code" }, "uq_stock_lot_product_id_code").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_stock_lot_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_stock_lot_tenant_company");
    }
}
