using System.Globalization;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Inventory;

namespace Decisao.Infrastructure;

internal static class StockWire
{
    /// <summary>Formats nullable stock quantities with four decimal places.</summary>
    public static string? Qty(decimal? value) => value?.ToString("F4", CultureInfo.InvariantCulture);
    /// <summary>Projects the warehouse fields used by synchronization clients.</summary>
    public static object Site(Warehouse w) => new { w.Id, w.StoreId, w.Code, w.Name, w.IsDefault, w.AllowSale, w.Active, w.Location };

    /// <summary>Builds a warehouse synchronization change.</summary>
    public static CatalogChange Change(Warehouse w) => new()
    {
        TenantId = w.TenantId, CompanyId = w.CompanyId, RecordId = w.Id, Entity = "warehouse",
        StoreId = w.StoreId, Payload = w.Archived ? null : JsonSerializer.Serialize(Site(w), JsonSerializerOptions.Web)
    };

    /// <summary>Builds a stock balance change including the supplied cost.</summary>
    public static CatalogChange Change(StockBalance b, decimal cost) => new()
    {
        TenantId = b.TenantId, CompanyId = b.CompanyId, RecordId = b.Id, Entity = "stock_balance", StoreId = b.StoreId,
        Payload = JsonSerializer.Serialize(new { b.Id, b.ProductId, b.VariantId, b.WarehouseId, b.StoreId,
            quantity = Qty(b.Quantity), reserved = Qty(b.Reserved), blocked = Qty(b.Blocked),
            available = Qty(b.Available), averageCost = Qty(cost), b.LastMovementAt, b.Location }, JsonSerializerOptions.Web)
    };
}
