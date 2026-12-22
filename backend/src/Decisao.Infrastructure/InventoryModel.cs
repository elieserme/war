using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal static class InventoryModel
{
    /// <summary>Maps inventory documents, positions and stock history.</summary>
    internal static void Configure(ModelBuilder model)
    {
        var warehouse = model.Entity<Warehouse>();
        warehouse.Property(x => x.Code).HasDefaultValue("PRINCIPAL");
        warehouse.Property(x => x.Active).HasDefaultValue(true).ValueGeneratedNever();
        warehouse.Property(x => x.AllowSale).HasDefaultValue(true).ValueGeneratedNever();
        warehouse.Property(x => x.IsDefault).HasDefaultValue(false).ValueGeneratedNever();
        warehouse.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Code }).IsUnique();
        warehouse.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId }).IsUnique().HasFilter("is_default");
        warehouse.HasAlternateKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id });
        model.Entity<Variant>().HasAlternateKey(x => new { x.TenantId, x.CompanyId, x.ProductId, x.Id });

        // Applies inventory scope and key conventions to a table.
        EntityTypeBuilder<T> Row<T>(string name) where T : StockRow
        {
            var b = model.Entity<T>();
            b.ToTable(name, "inventory");
            b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
            b.Property(x => x.Id).ValueGeneratedNever();
            return b;
        }
        // Links an inventory row to a parent within the same scope.
        void Ref<T,U>(EntityTypeBuilder<T> child, string column) where T : StockRow where U : class =>
            child.HasOne<U>().WithMany().HasForeignKey("TenantId", "CompanyId", column).OnDelete(DeleteBehavior.Restrict);
        // Configures the dimensions identifying a stock position.
        void Position<T>(EntityTypeBuilder<T> child) where T : StockRow
        {
            child.HasOne<Warehouse>().WithMany().HasForeignKey("TenantId", "CompanyId", "StoreId", "WarehouseId")
                .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.StoreId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            child.HasOne<Variant>().WithMany().HasForeignKey("TenantId", "CompanyId", "ProductId", "VariantId")
                .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.ProductId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        }
        var balance = Row<StockBalance>("balance");
        Position(balance);
        balance.HasIndex(x => new { x.TenantId, x.CompanyId, x.WarehouseId, x.VariantId }).IsUnique();
        balance.ToTable(t => t.HasCheckConstraint("ck_available", "reserved >= 0 AND blocked >= 0 AND quantity >= reserved + blocked"));
        var cost = Row<StockCost>("store_cost");
        Ref<StockCost, Store>(cost, "StoreId");
        Ref<StockCost, Variant>(cost, "VariantId");
        cost.HasIndex(x => new { x.TenantId, x.CompanyId, x.StoreId, x.VariantId }).IsUnique();
        cost.ToTable(t => t.HasCheckConstraint("ck_cost", "average >= 0 AND quantity >= 0"));
        var movement = Row<Movement>("movement");
        Position(movement);
        Ref<Movement, Movement>(movement, "ReversalOf");
        movement.Property(x => x.Lots).HasColumnType("jsonb");
        movement.HasIndex(x => new { x.TenantId, x.CompanyId, x.ReversalOf }).IsUnique();
        movement.HasIndex(x => new { x.TenantId, x.CompanyId, x.SourceId });
        movement.HasIndex(x => new { x.TenantId, x.CompanyId, x.VariantId, x.OccurredAt });
        movement.ToTable(t => t.HasCheckConstraint("ck_movement", "delta <> 0 AND unit_cost >= 0 AND balance_after >= 0"));
        var lot = Row<Lot>("lot");
        Ref<Lot, Variant>(lot, "VariantId");
        lot.HasIndex(x => new { x.TenantId, x.CompanyId, x.VariantId, x.Code }).IsUnique();
        var detail = Row<LotBalance>("lot_balance");
        Ref<LotBalance, Lot>(detail, "LotId");
        Ref<LotBalance, Warehouse>(detail, "WarehouseId");
        detail.HasIndex(x => new { x.TenantId, x.CompanyId, x.WarehouseId, x.LotId }).IsUnique();
        detail.ToTable(t => t.HasCheckConstraint("ck_lot_available", "reserved >= 0 AND quantity >= reserved"));
        var doc = Row<StockDocument>("document");
        Ref<StockDocument, Warehouse>(doc, "WarehouseId");
        Ref<StockDocument, Warehouse>(doc, "DestinationId");
        doc.Property(x => x.Lines).HasColumnType("jsonb");
        doc.HasIndex(x => new { x.TenantId, x.CompanyId, x.Kind, x.Status });
        doc.HasIndex(x => new { x.TenantId, x.CompanyId, x.Kind, x.Number }).IsUnique();

        foreach (var entity in model.Model.GetEntityTypes().Where(e => e.GetSchema() == "inventory"))
            foreach (var p in entity.GetProperties())
            {
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
                if (p.ClrType == typeof(decimal)) { p.SetPrecision(18); p.SetScale(4); }
            }
    }
}
