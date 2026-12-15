namespace Decisao.Desktop.Core.Data;

// The tables of the local database (docs/12 §7). The mirrors keep the columns the screens filter and
// sort by, and the record as the API answered it (Json); the children (items, payments, equipments)
// are in the Json. Money and quantities are decimal text, as in the API.

public sealed class MetaRow
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}

public sealed class SyncStateRow
{
    public required string Entity { get; set; }
    public string? Cursor { get; set; }
    public string? SyncedAt { get; set; }
}

public sealed class OutboxRow
{
    public required string Id { get; set; }
    public required string Kind { get; set; }
    public required string EntityId { get; set; }
    public required string Body { get; set; }
    /// <summary>pending, sent or conflict.</summary>
    public string Status { get; set; } = "pending";
    public int Attempts { get; set; }
    public string? NextTryAt { get; set; }
    public string? Error { get; set; }
    public required string CreatedAt { get; set; }
    public string? SentAt { get; set; }
}

public abstract class MirrorRow
{
    public required string Id { get; set; }
    public required string Json { get; set; }
}

public sealed class StoreRow : MirrorRow
{
    public string? Name { get; set; }
}

public sealed class WarehouseRow : MirrorRow
{
    public string? StoreId { get; set; }
    public string? Code { get; set; }
    public string? Name { get; set; }
    public bool? IsDefault { get; set; }
    public bool? Active { get; set; }
}

public sealed class CategoryRow : MirrorRow
{
    public string? ParentId { get; set; }
    public string? Name { get; set; }
    public bool? Active { get; set; }
}

public sealed class UnitRow : MirrorRow
{
    public string? Code { get; set; }
}

public sealed class BrandRow : MirrorRow
{
    public string? Name { get; set; }
}

public sealed class PaymentMethodRow : MirrorRow
{
    public string? Name { get; set; }
    public string? Kind { get; set; }
    public bool? AvailableInPos { get; set; }
    public bool? Active { get; set; }
}

public sealed class PaymentTermRow : MirrorRow
{
    public string? Name { get; set; }
    public bool? Active { get; set; }
}

public sealed class ProductRow : MirrorRow
{
    public string? Kind { get; set; }
    public string? Sku { get; set; }
    public string? Barcode { get; set; }
    public string? Name { get; set; }
    public string? CategoryId { get; set; }
    public string? SalePrice { get; set; }
    public bool? Active { get; set; }
}

public sealed class StockBalanceRow : MirrorRow
{
    public string? ProductId { get; set; }
    public string? WarehouseId { get; set; }
    public string? StoreId { get; set; }
    public string? Quantity { get; set; }
    public string? Available { get; set; }
}

public sealed class PartnerRow : MirrorRow
{
    public string? Document { get; set; }
    public string? Name { get; set; }
    public bool? Active { get; set; }
}

public sealed class CashSessionRow : MirrorRow
{
    public string? StoreId { get; set; }
    public string? OperatorId { get; set; }
    public string? Status { get; set; }
}

public sealed class SalesOrderRow : MirrorRow
{
    public string? Code { get; set; }
    public string? Status { get; set; }
    public string? StoreId { get; set; }
    public string? CustomerId { get; set; }
    public string? IssueDate { get; set; }
    public string? Total { get; set; }
    public bool? StockReview { get; set; }
}

public sealed class ServiceOrderRow : MirrorRow
{
    public string? Code { get; set; }
    public string? Status { get; set; }
    public string? StoreId { get; set; }
    public string? CustomerId { get; set; }
    public string? OpenedAt { get; set; }
}

/// <summary>An NFC-e asked from this computer (docs/11 §14, docs/12 §4.4): the document as the API answered it,
/// kept to follow it until final and to print it again. Not a mirror: the sync does not bring them.</summary>
public sealed class FiscalDocumentRow
{
    public required string Id { get; set; }
    public required string SaleId { get; set; }
    public required string Status { get; set; }
    public required string CreatedAt { get; set; }
    public required string Json { get; set; }
}
