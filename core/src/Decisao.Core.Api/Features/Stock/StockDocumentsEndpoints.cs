using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Stock;

/// <summary>
/// Port of api/internal/stock/documents.go: StockTransfer (/v1/stock/transfers) and InventoryCount (/v1/inventory-counts).
/// </summary>
public static partial class StockDocumentsEndpoints
{
    public const string TransferGuard = "stock.transfer";
    public const string InventoryGuard = "stock.inventory";

    public static readonly ResourceSpec TransferSpec = new()
    {
        Entity = "StockTransfer",
        Table = "stock_transfer",
        Permission = "stock",
        Guard = TransferGuard,
        SerializePresentedRecord = true,
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("fromWarehouseId", "from_warehouse_id", ColumnKind.Uuid, Required: true),
            new("toWarehouseId", "to_warehouse_id", ColumnKind.Uuid, Required: true),
            new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "draft"),
            new("completedAt", "completed_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
        ],
        Children =
        [
            new("items", "stock_transfer_item", "transfer_id", "id",
            [
                new("productId", "product_id", ColumnKind.Uuid, Required: true),
                new("quantity", "quantity", ColumnKind.Decimal, Required: true, DecimalScale: 4, MinValue: 0.0001m),
                new("received", "received", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("lost", "lost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("dispatchCost", "dispatch_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m),
                new("lots", "lots", ColumnKind.Json, DefaultValue: "[]"),
            ])
        ],
        SearchJsonFields = ["code", "notes"],
        Hooks = new TransferHooks()
    };

    public static readonly ResourceSpec InventorySpec = new()
    {
        Entity = "InventoryCount",
        Table = "inventory_count",
        Permission = "inventory",
        Guard = InventoryGuard,
        SerializePresentedRecord = true,
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("warehouseId", "warehouse_id", ColumnKind.Uuid, Required: true),
            new("blind", "blind", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
            new("scope", "scope", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "full|category|selected", DefaultValue: "full"),
            new("categoryId", "category_id", ColumnKind.Uuid),
            new("status", "status", ColumnKind.Text, Mode: FieldMode.ReadOnly, ExactFilter: true, DefaultValue: "open"),
            new("startedAt", "started_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("closedAt", "closed_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            new("notes", "notes", ColumnKind.Text, MaxLength: 5000),
        ],
        Children =
        [
            new("items", "inventory_count_item", "inventory_count_id", "id",
            [
                new("productId", "product_id", ColumnKind.Uuid, Required: true),
                new("expectedQuantity", "expected_quantity", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4),
                new("countedQuantity", "counted_quantity", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4),
                new("countedBy", "counted_by", ColumnKind.Uuid, Mode: FieldMode.ReadOnly),
                new("countedAt", "counted_at", ColumnKind.Instant, Mode: FieldMode.ReadOnly),
            ])
        ],
        SearchJsonFields = ["code", "notes"],
        Hooks = new InventoryHooks()
    };

    public static void MapStockDocumentsEndpoints(this IEndpointRouteBuilder routes)
    {
        MapReviewRoutes(routes);
        MapTransitRoutes(routes);
        StockReservations.Map(routes);
        // Stock transfers
        routes.MapPost("/v1/stock/transfers/{id:guid}/complete", CompleteTransferAsync)
            .WithTags("StockTransfers")
            .WithSummary("Complete a draft stock transfer and move balances between warehouses");

        routes.MapPost("/v1/stock/transfers/{id:guid}/cancel", CancelTransferAsync)
            .WithTags("StockTransfers")
            .WithSummary("Cancel a draft stock transfer");

        routes.MapCrudResource("/v1/stock/transfers", TransferSpec, "StockTransfers");

        // Inventory counts
        routes.MapPost("/v1/inventory-counts/{id:guid}/start", StartInventoryAsync)
            .WithTags("InventoryCounts")
            .WithSummary("Snapshot warehouse stock balances and start counting");

        routes.MapPut("/v1/inventory-counts/{id:guid}/items", CountInventoryItemsAsync)
            .WithTags("InventoryCounts")
            .WithSummary("Record counted quantities for inventory items");

        routes.MapPost("/v1/inventory-counts/{id:guid}/close", CloseInventoryAsync)
            .WithTags("InventoryCounts")
            .WithSummary("Close inventory count and generate stock adjustment movements");

        routes.MapPost("/v1/inventory-counts/{id:guid}/cancel", CancelInventoryAsync)
            .WithTags("InventoryCounts")
            .WithSummary("Cancel an open or counting inventory");

        routes.MapCrudResource("/v1/inventory-counts", InventorySpec, "InventoryCounts");
    }

    private static async Task<IResult> CompleteTransferAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, TransferGuard, ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TransferSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "concluir");

        var transfer = existing.Clone();
        var fromId = transfer.GetGuid("fromWarehouseId")!.Value;
        var toId = transfer.GetGuid("toWarehouseId")!.Value;
        if (await CheckWarehouseAsync(tx, caller, fromId, ct) != await CheckWarehouseAsync(tx, caller, toId, ct))
            throw ProblemException.Conflict("dispatch_required", "Use expedição para transferir entre lojas.");

        var childSpec = TransferSpec.Children[0];
        await StockService.CheckItemLotsAsync(tx, transfer, 0, required: true, ct);
        var lines = transfer.Children[0]
            .Select(r => new StockLine(
                (Guid)r.Get(childSpec, "productId")!,
                (decimal)r.Get(childSpec, "quantity")!,
                Lots: StockService.ItemLots(childSpec, r)))
            .ToArray();

        // Lock origin & destination in deterministic (warehouse_id, product_id) order to prevent A->B / B->A deadlocks
        var products = await StockService.LoadProductsAsync(tx, lines.Select(l => l.ProductId), ct);
        var keys = new List<BalanceKey>(lines.Length * 2);
        foreach (var l in lines)
        {
            if (products.TryGetValue(l.ProductId, out var p) && p.IsStocked)
            {
                keys.Add(new BalanceKey(fromId, l.ProductId));
                keys.Add(new BalanceKey(toId, l.ProductId));
            }
        }
        await StockService.LockBalanceKeysAsync(tx, keys, ct);

        var outs = await StockService.MoveLinesAsync(
            tx, fromId, StockService.DirectionOut,
            new StockMoveSource("transfer_out", "stock_transfer", id), lines, allowNegative: false, ct);

        var ins = new StockLine[lines.Length];
        for (var i = 0; i < lines.Length; i++)
            ins[i] = lines[i] with { UnitCost = outs[i]?.UnitCost };

        await StockService.MoveLinesAsync(
            tx, toId, StockService.DirectionIn,
            new StockMoveSource("transfer_in", "stock_transfer", id), ins, allowNegative: false, ct);

        transfer.Set("status", "completed");
        transfer.Set("completedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, transfer, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, transfer, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CancelTransferAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, TransferGuard, ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TransferSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        await CheckWarehouseAsync(tx, caller, existing.GetGuid("fromWarehouseId")!.Value, ct);
        await CheckWarehouseAsync(tx, caller, existing.GetGuid("toWarehouseId")!.Value, ct);
        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");

        var updated = existing.Clone();
        updated.Set("status", "cancelled");
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }
}
