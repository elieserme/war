using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ClientFlows(ModelBuilder model)
    {
        foreach (var name in new[] { "operation_receipt", "stock_reservation", "annual_seat_cycle", "seat_addon" })
        {
            var table = model.Entity(name);
            table.ToTable(name);
            table.Property<Guid>("tenant_id");
            table.Property<Guid>("company_uuid");
            table.Property<Guid>("id").ValueGeneratedNever();
            table.Property<DateTimeOffset>("created_at");
            table.Property<DateTimeOffset?>("deleted_at");
            table.HasKey("tenant_id", "company_uuid", "id").HasName($"pk_{name}");
            table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
                .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName($"fk_{name}_company");
        }

        var receipt = model.Entity("operation_receipt");
        receipt.Property<Guid>("actor_id");
        receipt.Property<Guid>("document_id");
        receipt.Property<string>("kind").IsRequired();
        receipt.Property<byte[]>("request_hash").IsRequired();
        receipt.Property<string>("body").IsRequired();
        receipt.HasIndex("tenant_id", "company_uuid", "kind", "document_id", "created_at");

        var reservation = model.Entity("stock_reservation");
        reservation.Property<Guid>("warehouse_id");
        reservation.Property<string>("body").HasColumnType("jsonb").IsRequired();
        reservation.Property<string>("status").IsRequired();
        reservation.HasOne("warehouse", null).WithMany().HasForeignKey("company_uuid", "warehouse_id")
            .HasPrincipalKey("company_uuid", "id").OnDelete(DeleteBehavior.NoAction);
        reservation.HasIndex("tenant_id", "company_uuid", "status", "created_at");

        var cycle = model.Entity("annual_seat_cycle");
        cycle.Property<DateOnly>("starts_on");
        cycle.Property<DateOnly>("ends_on");
        cycle.Property<decimal>("unit_price").HasPrecision(15, 2);
        cycle.HasIndex("tenant_id", "starts_on").IsUnique();
        cycle.ToTable(t => t.HasCheckConstraint("ck_seat_cycle", "starts_on < ends_on and unit_price >= 0"));
        var addon = model.Entity("seat_addon");
        addon.Property<Guid>("cycle_id");
        addon.Property<Guid?>("invoice_id");
        addon.HasOne("invoice", null).WithMany().HasForeignKey("invoice_id").OnDelete(DeleteBehavior.NoAction);
        addon.Property<int>("quantity");
        addon.HasOne("annual_seat_cycle", null).WithMany().HasForeignKey("tenant_id", "company_uuid", "cycle_id")
            .OnDelete(DeleteBehavior.NoAction);
        addon.HasIndex("tenant_id", "company_uuid", "created_at", "id");
        addon.ToTable(t => t.HasCheckConstraint("ck_seat_quantity", "quantity > 0"));
    }
}
