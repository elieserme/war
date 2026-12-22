namespace Decisao.Domain.Inventory;

public abstract class StockRow : ICompanyRow
{
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; } = Ids.New();
}

public sealed class StockBalance : StockRow
{
    public Guid WarehouseId { get; set; }
    public Guid StoreId { get; set; }
    public Guid ProductId { get; set; }
    public Guid VariantId { get; set; }
    public decimal Quantity { get; set; }
    public decimal Reserved { get; set; }
    public decimal Blocked { get; set; }
    public string? Location { get; set; }
    public DateTime? LastMovementAt { get; set; }
    public decimal Available => Quantity - Reserved - Blocked;
}

public sealed class StockCost : StockRow
{
    public Guid StoreId { get; set; }
    public Guid VariantId { get; set; }
    public decimal Quantity { get; set; }
    public decimal Average { get; set; }

    /// <summary>Updates stock quantity and valuation, accounting for reversed receipts.</summary>
    public void Apply(decimal delta, decimal cost, bool undoEntry)
    {
        var after = Quantity + delta;
        if (after < 0) throw new InvalidOperationException("Inconsistent store balance.");
        if (after > 0 && (delta > 0 || undoEntry))
        {
            var next = (Quantity * Average + delta * cost) / after;
            if (next < 0) throw new InvalidOperationException("Cost reconciliation required.");
            Average = decimal.Round(next, 4, MidpointRounding.ToEven);
        }
        Quantity = after;
    }
}

public sealed class Movement : StockRow
{
    public Guid ProductId { get; set; }
    public Guid VariantId { get; set; }
    public Guid WarehouseId { get; set; }
    public Guid StoreId { get; set; }
    public Guid SourceId { get; set; }
    public Guid? ReversalOf { get; set; }
    public Guid CreatedBy { get; set; }
    public required string WarehouseCode { get; set; }
    public required string Name { get; set; }
    public required string Sku { get; set; }
    public required string SourceType { get; set; }
    public required string Reason { get; set; }
    public decimal Delta { get; set; }
    public decimal UnitCost { get; set; }
    public decimal AverageCostAfter { get; set; }
    public decimal BalanceAfter { get; set; }
    public string? Notes { get; set; }
    public string Lots { get; set; } = "[]";
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}

public sealed class Lot : StockRow
{
    public string? BatchCode { get; set; }
    public Guid VariantId { get; set; }
    public required string Code { get; set; }
    public required string Kind { get; set; }
    public DateOnly? ExpirationDate { get; set; }
    public DateOnly? ManufacturingDate { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class LotBalance : StockRow
{
    public Guid WarehouseId { get; set; }
    public Guid LotId { get; set; }
    public decimal Quantity { get; set; }
    public decimal Reserved { get; set; }
}

public sealed class StockDocument : StockRow
{
    public Guid WarehouseId { get; set; }
    public Guid? DestinationId { get; set; }
    public Guid ActorId { get; set; }
    public required string Kind { get; set; }
    public required string Status { get; set; }
    public required string Fingerprint { get; set; }
    public long Number { get; set; }
    public string? Scope { get; set; }
    public Guid? CategoryId { get; set; }
    public string? Notes { get; set; }
    public string? Reference { get; set; }
    public string Lines { get; set; } = "[]";
    public bool Freeze { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
}
