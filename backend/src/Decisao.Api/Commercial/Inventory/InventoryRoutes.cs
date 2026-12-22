using System.Text.Json.Serialization;
using Decisao.Api.Auth;

namespace Decisao.Api.Commercial;

internal sealed record NewStore(string Name);
internal sealed record WarehouseInput(Guid StoreId, string Code, string Name, bool IsDefault = false,
    bool Active = true, bool AllowSale = true, string? Location = null);
internal sealed record Batch(string Code, decimal Quantity = 1, DateOnly? ExpirationDate = null,
    DateOnly? ManufacturingDate = null, Guid? LotId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BatchCode = null);
internal sealed record Item(Guid ProductId, Guid? VariantId = null, decimal? Quantity = null,
    string? Direction = null, decimal? UnitCost = null, decimal? NewQuantity = null, string? Notes = null,
    Batch[]? Lots = null, decimal? CountedQuantity = null, Guid? PackageId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ExpectedPending = null);
internal sealed record Command(Guid WarehouseId = default, Item[]? Items = null, Guid? Id = null,
    string? Reason = null, string? Notes = null, Guid FromWarehouseId = default, Guid ToWarehouseId = default,
    string Scope = "full", Guid? CategoryId = null, bool Freeze = true, string? Reference = null,
    DateTime? ExpiresAt = null, bool Offline = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Blind = false);
internal sealed record Line(Guid Id, Guid ProductId, Guid VariantId, decimal Quantity, Batch[] Lots,
    decimal? UnitCost = null, decimal Received = 0, decimal? Expected = null, decimal? Counted = null,
    Guid? CountedBy = null, DateTime? CountedAt = null, string? Direction = null, string? Notes = null,
    decimal Consumed = 0, decimal Lost = 0);
internal sealed record BinInput(string? Location);

internal static class InventoryRoutes
{
    /// <summary>Maps stock queries and document commands to the inventory service.</summary>
    public static void MapInventory(this RouteGroupBuilder api)
    {
        api.MapPost("/stores", (AuthFlow f, NewStore body) => f.Commercial.Inventory.AddStore(body));
        api.MapGet("/warehouses", (AuthFlow f) => f.Commercial.Inventory.Warehouses());
        api.MapGet("/warehouses/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Inventory.Warehouses(id));
        api.MapPost("/warehouses", (AuthFlow f, WarehouseInput input) => f.Commercial.Inventory.SaveWarehouse(null, input));
        api.MapPut("/warehouses/{id:guid}", (AuthFlow f, Guid id, WarehouseInput input) => f.Commercial.Inventory.SaveWarehouse(id, input));
        api.MapDelete("/warehouses/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Inventory.ArchiveWarehouse(id));
        api.MapGet("/stock/balances", (AuthFlow f) => f.Commercial.Inventory.Balances());
        api.MapPut("/stock/balances/{id:guid}/location", (AuthFlow f, Guid id, BinInput body) => f.Commercial.Inventory.Location(id, body));
        api.MapGet("/stock/movements", (AuthFlow f) => f.Commercial.Inventory.Movements());
        api.MapGet("/products/{id:guid}/stock", (AuthFlow f, Guid id) => f.Commercial.Inventory.Balances(id));
        api.MapGet("/products/{id:guid}/movements", (AuthFlow f, Guid id) => f.Commercial.Inventory.Movements(id));
        api.MapPost("/stock/adjustments", (AuthFlow f, Command body) => f.Commercial.Inventory.Adjust(body));
        api.MapPost("/stock/movements/{id:guid}/reverse", (AuthFlow f, Guid id) => f.Commercial.Inventory.Reverse(id));
        api.MapPost("/inventory-counts/blind", (AuthFlow f, Command body) =>
            f.Commercial.Inventory.CreateDocument("count",body with { Blind = true }));
        api.MapGet("/stock/lots", (AuthFlow f) => f.Commercial.Inventory.Lots());
        api.MapGet("/stock/lots/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Inventory.Lots(id));
        api.MapGet("/stock/lots/{id:guid}/trace", (AuthFlow f, Guid id) => f.Commercial.Inventory.Lots(id, true));
        foreach (var (route, kind) in new[] { ("stock/transfers","transfer"), ("inventory-counts","count"),
            ("stock/reservations","reservation"), ("stock/blocks","block"), ("stock/reviews","review") })
        {
            var group = api.MapGroup("/" + route);
            group.MapGet("", (AuthFlow f) => f.Commercial.Inventory.Documents(kind));
            group.MapGet("/{id:guid}", (AuthFlow f, Guid id) => f.Commercial.Inventory.Documents(kind, id));
            if (kind != "review") group.MapPost("", (AuthFlow f, Command body) => f.Commercial.Inventory.CreateDocument(kind, body));
            if (kind == "count") group.MapPut("/{id:guid}/items", (AuthFlow f, Guid id, Command body) =>
                f.Commercial.Inventory.Action(kind, id, "items", body));
            group.MapPost("/{id:guid}/{action}", (AuthFlow f, Guid id, string action, Command? body) =>
                f.Commercial.Inventory.Action(kind, id, action, body));
        }
    }
}
