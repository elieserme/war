using Decisao.Api.Core;
using Decisao.Api.Registers;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Stock;

// Where the stock is, in a store; one default per store (03 §6)
public sealed class Warehouse : TenantModel
{
    private string? code;

    [NotNull]
    public Guid? StoreId { get; set; }

    // Kept in upper case
    [NotBlank, Size(max: 20)]
    public string? Code { get => code; set => code = value?.Trim().ToUpperInvariant(); }

    [NotBlank, Size(max: 255)]
    public string? Name { get; set; }

    // Setting a default unsets the previous one of the store
    public bool IsDefault { get; set; }

    // Sales may take from it
    public bool AllowSale { get; set; } = true;

    public bool Active { get; set; } = true;
}

/// <summary>
/// Balance of a product in a warehouse, kept by StockService in the transaction of each
/// movement (03 §6); derived, so not audited. available = quantity - reservedQuantity.
/// </summary>
public sealed class StockBalance : ITenantEntity
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = "";
    public Guid ProductId { get; set; }
    public Guid WarehouseId { get; set; }

    [Precision(15, 4)]
    public decimal Quantity { get; set; }

    [Precision(15, 4)]
    public decimal ReservedQuantity { get; set; }

    [Precision(15, 4)]
    public decimal AverageCost { get; set; }

    public DateTimeOffset? LastMovementAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public decimal Available => Quantity - ReservedQuantity;
}

/// <summary>
/// An immutable stock movement (03 §6): a correction is another movement, the reversal.
/// Not audited, as it is the history itself.
/// </summary>
public sealed class StockMovement : ITenantEntity
{
    public const string In = "in";
    public const string Out = "out";

    public Guid Id { get; set; } = Ids.New();
    public string TenantId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = Clock.Now();
    public Guid? CreatedBy { get; set; }
    public Guid ProductId { get; set; }
    public Guid WarehouseId { get; set; }
    public required string Direction { get; set; }

    // initial, purchase, sale, sale_return, service_order, service_order_return, adjustment,
    // transfer_in, transfer_out, inventory, loss, internal_use or reversal
    public required string Reason { get; set; }

    [Precision(15, 4)]
    public decimal Quantity { get; set; }

    [Precision(15, 4)]
    public decimal UnitCost { get; set; }

    [Precision(15, 2)]
    public decimal TotalCost { get; set; }

    [Precision(15, 4)]
    public decimal BalanceAfter { get; set; }

    [Precision(15, 4)]
    public decimal AverageCostAfter { get; set; }

    // sales_order, purchase_receipt, service_order, stock_transfer, inventory_count or manual
    public string? SourceType { get; set; }
    public Guid? SourceId { get; set; }
    public Guid? ReversalOf { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = Clock.Now();
}

// Transfer between two warehouses: draft, then completed (moves the stock) or cancelled (03 §6)
public sealed class StockTransfer : TenantModel
{
    [ReadOnlyApi]
    public long? Number { get; set; }

    // TRF-000001
    [ReadOnlyApi]
    public string? Code { get; set; }

    [NotNull]
    public Guid? FromWarehouseId { get; set; }

    [NotNull]
    public Guid? ToWarehouseId { get; set; }

    // draft, completed or cancelled
    [ReadOnlyApi]
    public string? Status { get; set; } = "draft";

    [ReadOnlyApi]
    public DateTimeOffset? CompletedAt { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }

    [NotEmpty, Size(max: 500), Valid]
    public List<StockTransferItem> Items { get; set; } = [];
}

public sealed class StockTransferItem : ChildModel
{
    [NotNull]
    public Guid? ProductId { get; set; }

    [NotNull, DecimalMin("0", false), Digits(11, 4), Precision(15, 4)]
    public decimal? Quantity { get; set; }
}

/// <summary>
/// Inventory count of a warehouse (03 §6): open, counting (after the snapshot of the
/// balances), then closed (adjusts the differences) or cancelled.
/// </summary>
public sealed class InventoryCount : TenantModel
{
    [ReadOnlyApi]
    public long? Number { get; set; }

    // INV-000001
    [ReadOnlyApi]
    public string? Code { get; set; }

    [NotNull]
    public Guid? WarehouseId { get; set; }

    // full: every product with stock control; category: those of categoryId and below; selected: the items given
    [NotNull, Pattern("full|category|selected")]
    public string? Scope { get; set; } = "full";

    public Guid? CategoryId { get; set; }

    // open, counting, closed or cancelled
    [ReadOnlyApi]
    public string? Status { get; set; } = "open";

    [ReadOnlyApi]
    public DateTimeOffset? StartedAt { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? ClosedAt { get; set; }

    [Size(max: 5000)]
    public string? Notes { get; set; }

    [Size(max: 20000), Valid]
    public List<InventoryCountItem> Items { get; set; } = [];
}

// A product of an inventory count: expected when the count starts, counted by PUT /items
public sealed class InventoryCountItem : ChildModel
{
    [NotNull]
    public Guid? ProductId { get; set; }

    // Snapshot of the balance when the count started
    [ReadOnlyApi, Precision(15, 4)]
    public decimal? ExpectedQuantity { get; set; }

    [ReadOnlyApi, Precision(15, 4)]
    public decimal? CountedQuantity { get; set; }

    [ReadOnlyApi]
    public Guid? CountedBy { get; set; }

    [ReadOnlyApi]
    public DateTimeOffset? CountedAt { get; set; }

    // counted - expected; null while not counted
    public decimal? Difference => CountedQuantity is null || ExpectedQuantity is null ? null : CountedQuantity - ExpectedQuantity;
}

public static class StockSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<Warehouse>(e =>
        {
            e.UniqueInTenant(nameof(Warehouse.Code));
            e.HasIndex(w => w.StoreId);
            e.HasIndex(w => w.StoreId).IsUnique().HasFilter("is_default").HasDatabaseName("uq_warehouse_default");
            e.References<Warehouse, Store>(nameof(Warehouse.StoreId));
        });
        model.Entity<StockBalance>(e =>
        {
            e.UniqueInTenant(nameof(StockBalance.ProductId), nameof(StockBalance.WarehouseId));
            e.HasIndex(b => b.WarehouseId);
            e.References<StockBalance, Product>(nameof(StockBalance.ProductId));
            e.References<StockBalance, Warehouse>(nameof(StockBalance.WarehouseId));
        });
        model.Entity<StockMovement>(e =>
        {
            e.HasIndex(m => new { m.ProductId, m.OccurredAt });
            e.HasIndex(m => new { m.SourceType, m.SourceId });
            e.HasIndex(m => m.ReversalOf);
            e.Property(m => m.Direction).HasMaxLength(3);
            e.Property(m => m.Reason).HasMaxLength(30);
            e.Property(m => m.SourceType).HasMaxLength(30);
            e.References<StockMovement, Product>(nameof(StockMovement.ProductId));
            e.References<StockMovement, Warehouse>(nameof(StockMovement.WarehouseId));
            e.References<StockMovement, StockMovement>(nameof(StockMovement.ReversalOf));
        });
        model.Entity<StockTransfer>(e =>
        {
            e.UniqueInTenant(nameof(StockTransfer.Number));
            e.Property(t => t.Number).IsRequired();
            e.Property(t => t.Code).IsRequired();
            e.Property(t => t.Status).IsRequired();
            e.Children(t => t.Items, "TransferId");
            e.References<StockTransfer, Warehouse>(nameof(StockTransfer.FromWarehouseId));
            e.References<StockTransfer, Warehouse>(nameof(StockTransfer.ToWarehouseId));
        });
        model.Entity<StockTransferItem>(e => e.References<StockTransferItem, Product>(nameof(StockTransferItem.ProductId)));
        model.Entity<InventoryCount>(e =>
        {
            e.UniqueInTenant(nameof(InventoryCount.Number));
            e.Property(t => t.Number).IsRequired();
            e.Property(t => t.Code).IsRequired();
            e.Property(t => t.Status).IsRequired();
            e.Children(c => c.Items, "InventoryCountId");
            e.References<InventoryCount, Warehouse>(nameof(InventoryCount.WarehouseId));
            e.References<InventoryCount, ProductCategory>(nameof(InventoryCount.CategoryId));
        });
        model.Entity<InventoryCountItem>(e =>
        {
            e.UniqueInTenant("InventoryCountId", nameof(InventoryCountItem.ProductId));
            e.References<InventoryCountItem, Product>(nameof(InventoryCountItem.ProductId));
        });
    }
}
