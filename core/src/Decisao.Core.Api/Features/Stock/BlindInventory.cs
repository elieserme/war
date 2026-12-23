using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockDocumentsEndpoints
{
    private static void MapReviewRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/inventory-counts").WithTags("InventoryCounts");
        group.MapPost("/blind", CreateBlindAsync).WithSummary("Open a blind inventory count").Produces<JsonObject>(201);
        group.MapPost("/{id:guid}/submit", ReviewAsync).WithSummary("Submit a complete blind count").Produces<JsonObject>();
        group.MapPost("/{id:guid}/recount", ReviewAsync).WithSummary("Request a fresh blind count").Produces<JsonObject>();
        group.MapPost("/{id:guid}/approve", CloseInventoryAsync).WithSummary("Approve the count and adjust stock").Produces<JsonObject>();
    }

    internal static async Task<Guid> CheckWarehouseAsync(DbWriteTx tx, CallerContext caller, Guid warehouse, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select store_id from warehouse where tenant_id=$1 and company_uuid=$2 and id=$3 and deleted_at is null for share
            """);
        OperationReceipt.Scope(cmd, caller);
        cmd.Parameters.AddWithValue(warehouse);
        var store = await cmd.ExecuteScalarAsync(ct);
        if (store is null) throw ProblemException.Invalid("warehouseId", "Depósito inexistente.");
        if (store is not Guid id) throw ProblemException.NotFound();
        caller.RequireStoreAccess(id);
        return id;
    }

    private static async Task<IResult> CreateBlindAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, InventoryGuard, ct);
        var body = await GenericCrudEngine.ReadJsonObjectAsync(ctx, ct);
        var record = GenericCrudEngine.ParseAndValidateRecord(InventorySpec, body);
        record.Set("blind", true);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await InventorySpec.Hooks.ValidateAsync(tx, caller, record, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, record, ct);
        await tx.CommitAsync(ct);
        return Results.Text(GenericCrudEngine.PresentRecord(caller, record).ToJsonString(), "application/json", statusCode: 201);
    }

    private static async Task<IResult> ReviewAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, InventoryGuard, ct);
        var recount = ctx.Request.Path.Value!.TrimEnd('/').EndsWith("/recount", StringComparison.OrdinalIgnoreCase);
        if (recount) caller.Require("stock.adjust");
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var original = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId,
            InventorySpec, id, true, ct) ?? throw ProblemException.NotFound();
        var warehouse = original.GetGuid("warehouseId")!.Value;
        await CheckWarehouseAsync(tx, caller, warehouse, ct);
        var status = original.GetString("status")!;
        if (!original.GetBool("blind") || status != (recount ? "pending_approval" : "counting"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "revisar");
        var count = original.Clone();
        var items = count.Children[0];
        var spec = InventorySpec.Children[0];
        if (recount)
        {
            var balances = await LoadWarehouseBalancesAsync(tx, warehouse, ct);
            foreach (var row in items)
            {
                row.Set(spec, "expectedQuantity", balances.GetValueOrDefault((Guid)row.Get(spec, "productId")!));
                foreach (var key in new[] { "countedQuantity", "countedBy", "countedAt" }) row.Set(spec, key, null);
            }
            count.Set("notes", null);
            count.Set("status", "counting");
        }
        else
        {
            if (items.Count == 0 || items.Any(r => r.Get(spec, "countedQuantity") is null))
                throw ProblemException.Conflict("incomplete_count", "Conte todos os produtos.");
            count.Set("notes", OperationReceipt.Reason(await GenericCrudEngine.ReadJsonObjectAsync(ctx, ct)));
            count.Set("status", "pending_approval");
        }
        await GenericCrudEngine.UpdateRecordAsync(tx, original, count, ct);
        await tx.CommitAsync(ct);
        return Results.Text(GenericCrudEngine.PresentRecord(caller, count).ToJsonString(), "application/json");
    }
}
