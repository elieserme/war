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
public static class StockDocumentsEndpoints
{
    public const string TransferGuard = "stock.transfer";
    public const string InventoryGuard = "stock.inventory";

    public static readonly ResourceSpec TransferSpec = new()
    {
        Entity = "StockTransfer",
        Table = "stock_transfer",
        Permission = "stock",
        Guard = TransferGuard,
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
        Fields =
        [
            new("number", "number", ColumnKind.BigInt, Mode: FieldMode.ReadOnly),
            new("code", "code", ColumnKind.Text, Mode: FieldMode.ReadOnly),
            new("warehouseId", "warehouse_id", ColumnKind.Uuid, Required: true),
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

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TransferSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "concluir");

        var transfer = existing.Clone();
        var fromId = transfer.GetGuid("fromWarehouseId")!.Value;
        var toId = transfer.GetGuid("toWarehouseId")!.Value;
        await StockService.RequireWarehouseAsync(tx, fromId, "fromWarehouseId", ct);
        await StockService.RequireWarehouseAsync(tx, toId, "toWarehouseId", ct);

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
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TransferSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "draft")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");

        var updated = existing.Clone();
        updated.Set("status", "cancelled");
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> StartInventoryAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, InventoryGuard, ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, InventorySpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "open")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "iniciar");

        var count = existing.Clone();
        var warehouseId = count.GetGuid("warehouseId")!.Value;
        await StockService.RequireWarehouseAsync(tx, warehouseId, "warehouseId", ct);

        var childSpec = InventorySpec.Children[0];
        var scope = count.GetString("scope") ?? "full";
        var productIds = new List<Guid>();

        if (scope == "selected")
        {
            foreach (var row in count.Children[0])
                if (row.Get(childSpec, "productId") is Guid pid) productIds.Add(pid);
        }
        else
        {
            var qb = new SqlQueryBuilder("select id from product where tenant_id = ").BindTenant(caller.CompanyId)
                .Push(" and controls_stock and active and tracking = 'none'");
            if (scope == "category")
            {
                qb.Push(" and category_id in ");
                ProductsEndpoints.PushSubcategoriesSql(qb, caller.CompanyId, count.GetGuid("categoryId")!.Value);
            }
            qb.Push(" order by name");
            await using var cmd = qb.BuildCommand(tx.Connection, tx.Transaction);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) productIds.Add(r.GetGuid(0));
        }

        var balances = await LoadWarehouseBalancesAsync(tx, warehouseId, ct);
        var nextItems = new List<ChildRow>(productIds.Count);
        foreach (var pid in productIds)
        {
            var item = count.Children[0].FirstOrDefault(r => r.Get(childSpec, "productId") is Guid g && g == pid)
                ?? new ChildRow(childSpec.Fields.Count);
            item.Set(childSpec, "productId", pid);
            item.Set(childSpec, "expectedQuantity", balances.TryGetValue(pid, out var qty) ? qty : 0m);
            nextItems.Add(item);
        }

        count.Children[0].Clear();
        count.Children[0].AddRange(nextItems);
        count.Set("status", "counting");
        count.Set("startedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, count, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, count, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CountInventoryItemsAsync(HttpContext ctx, Guid id, InventoryCountItemsRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, InventoryGuard, ct);
        var errors = new ValidationErrors();
        if (req.Items is null || req.Items.Length == 0)
            errors.Add("items", "não deve estar vazio");
        else
        {
            for (var i = 0; i < req.Items.Length; i++)
            {
                if (req.Items[i].ProductId is null) errors.Add($"items[{i}].productId", "não deve ser nulo");
                if (req.Items[i].CountedQuantity is null || req.Items[i].CountedQuantity < 0m)
                    errors.Add($"items[{i}].countedQuantity", "deve ser maior ou igual a 0");
            }
        }
        errors.ThrowIfAny();

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, InventorySpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "counting")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "contar");

        var count = existing.Clone();
        var childSpec = InventorySpec.Children[0];
        var warehouseId = count.GetGuid("warehouseId")!.Value;
        Dictionary<Guid, decimal>? balances = null;

        for (var i = 0; i < req.Items!.Length; i++)
        {
            var pid = req.Items[i].ProductId!.Value;
            var row = count.Children[0].FirstOrDefault(r => r.Get(childSpec, "productId") is Guid g && g == pid);
            if (row is null)
            {
                var pMap = await StockService.LoadProductsAsync(tx, [pid], ct);
                if (!pMap.TryGetValue(pid, out var p))
                    throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
                if (!p.ControlsStock)
                    throw ProblemException.Invalid($"items[{i}].productId", $"{p.Sku} não controla estoque.");

                balances ??= await LoadWarehouseBalancesAsync(tx, warehouseId, ct);
                row = new ChildRow(childSpec.Fields.Count) { Id = Guid.CreateVersion7() };
                row.Set(childSpec, "productId", pid);
                row.Set(childSpec, "expectedQuantity", balances.TryGetValue(pid, out var q) ? q : 0m);
                count.Children[0].Add(row);
            }

            row.Set(childSpec, "countedQuantity", StockService.Scale(req.Items[i].CountedQuantity!.Value, 4));
            row.Set(childSpec, "countedBy", caller.UserId);
            row.Set(childSpec, "countedAt", tx.Now);
        }

        await GenericCrudEngine.UpdateRecordAsync(tx, existing, count, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, count, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CloseInventoryAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, InventoryGuard, ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, InventorySpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "counting")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "fechar");

        var count = existing.Clone();
        var childSpec = InventorySpec.Children[0];
        var warehouseId = count.GetGuid("warehouseId")!.Value;

        var ins = new List<StockLine>();
        var outs = new List<StockLine>();
        foreach (var row in count.Children[0])
        {
            if (row.Get(childSpec, "countedQuantity") is not decimal counted ||
                row.Get(childSpec, "expectedQuantity") is not decimal expected)
                continue;

            var diff = counted - expected;
            if (diff == 0m) continue;

            var pid = (Guid)row.Get(childSpec, "productId")!;
            var line = new StockLine(pid, Math.Abs(diff));
            if (diff > 0m) ins.Add(line);
            else outs.Add(line);
        }

        var source = new StockMoveSource("inventory", "inventory_count", id);
        var allProducts = ins.Select(l => l.ProductId).Concat(outs.Select(l => l.ProductId)).ToArray();
        await StockService.LockBalancesAsync(tx, allProducts, warehouseId, ct);

        await StockService.MoveLinesAsync(tx, warehouseId, StockService.DirectionOut, source, outs, allowNegative: true, ct);
        await StockService.MoveLinesAsync(tx, warehouseId, StockService.DirectionIn, source, ins, allowNegative: true, ct);

        count.Set("status", "closed");
        count.Set("closedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, count, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, count, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> CancelInventoryAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, InventoryGuard, ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, InventorySpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("open" or "counting"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "cancelar");

        var updated = existing.Clone();
        updated.Set("status", "cancelled");
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<Dictionary<Guid, decimal>> LoadWarehouseBalancesAsync(DbWriteTx tx, Guid warehouseId, CancellationToken ct)
    {
        var map = new Dictionary<Guid, decimal>();
        await using var cmd = tx.CreateCommand("select product_id, quantity from stock_balance where tenant_id = public.core_tenant($1) and warehouse_id = $2");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(warehouseId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            map[r.GetGuid(0)] = r.GetDecimal(1);
        return map;
    }

    private static async Task ValidateDocumentItemsAsync(DbWriteTx tx, CrudRecord record, string docName, bool forbidTracked, CancellationToken ct)
    {
        var childSpec = record.Spec.Children[0];
        var ids = record.Children[0].Select(r => (Guid)r.Get(childSpec, "productId")!).ToArray();
        var products = await StockService.LoadProductsAsync(tx, ids, ct);
        var seen = new HashSet<Guid>();

        for (var i = 0; i < ids.Length; i++)
        {
            var field = $"items[{i}].productId";
            if (!products.TryGetValue(ids[i], out var p))
                throw ProblemException.Invalid(field, "Produto não encontrado.");
            if (!p.ControlsStock)
                throw ProblemException.Invalid(field, $"{p.Sku} não controla estoque.");
            if (!seen.Add(ids[i]))
                throw ProblemException.Invalid(field, $"Produto repetido na {docName}.");
            if (forbidTracked && p.IsTracked)
                throw ProblemException.Invalid(field, $"{p.Sku} é rastreado por lote ou série: ajuste o estoque dele informando os lotes.");
        }
    }

    private sealed class TransferHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, "draft");
            }
            else if (record.Get("number") is null)
            {
                var (number, code) = await tx.NextDocumentNumberAsync("stock_transfer", ct);
                record.Set("number", number);
                record.Set("code", code);
                record.Set("status", "draft");
                record.Set("completedAt", null);
            }

            var fromId = record.GetGuid("fromWarehouseId");
            var toId = record.GetGuid("toWarehouseId");
            await StockService.RequireWarehouseAsync(tx, fromId, "fromWarehouseId", ct);
            await StockService.RequireWarehouseAsync(tx, toId, "toWarehouseId", ct);
            if (fromId == toId)
                throw ProblemException.Invalid("toWarehouseId", "O destino deve ser outro depósito.");

            if (record.Children[0].Count == 0)
                throw ProblemException.Invalid("items", "não deve estar vazio");
            if (record.Children[0].Count > 500)
                throw ProblemException.Invalid("items", "Máximo de 500 itens.");

            await ValidateDocumentItemsAsync(tx, record, "transferência", forbidTracked: false, ct);
            await StockService.CheckItemLotsAsync(tx, record, 0, required: false, ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "draft");
            return Task.CompletedTask;
        }
    }

    private sealed class InventoryHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, "open");
            }
            else if (record.Get("number") is null)
            {
                var (number, code) = await tx.NextDocumentNumberAsync("inventory_count", ct);
                record.Set("number", number);
                record.Set("code", code);
                record.Set("status", "open");
                record.Set("startedAt", null);
                record.Set("closedAt", null);
            }

            var childSpec = InventorySpec.Children[0];
            foreach (var row in record.Children[0])
            {
                row.Set(childSpec, "expectedQuantity", null);
                row.Set(childSpec, "countedQuantity", null);
                row.Set(childSpec, "countedBy", null);
                row.Set(childSpec, "countedAt", null);
            }

            await StockService.RequireWarehouseAsync(tx, record.GetGuid("warehouseId"), "warehouseId", ct);

            var scope = record.GetString("scope") ?? "full";
            if (scope == "category")
            {
                var catId = record.GetGuid("categoryId");
                if (catId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.ProductCategorySpec, catId.Value, ct))
                    throw ProblemException.Invalid("categoryId", "Informe uma categoria existente.");
            }

            var selected = scope == "selected";
            if (selected == (record.Children[0].Count == 0))
                throw ProblemException.Invalid("items", selected ? "Informe os produtos da contagem." : "Os itens vêm dos saldos ao iniciar a contagem.");

            await ValidateDocumentItemsAsync(tx, record, "contagem", forbidTracked: true, ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "open");
            return Task.CompletedTask;
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view)
        {
            if (view["items"] is not JsonArray arr) return;
            foreach (var node in arr)
            {
                if (node is not JsonObject item) continue;
                if (TryGetDec(item["countedQuantity"], out var counted) &&
                    TryGetDec(item["expectedQuantity"], out var expected))
                {
                    item["difference"] = Math.Round(counted - expected, 4, MidpointRounding.AwayFromZero)
                        .ToString("F4", CultureInfo.InvariantCulture);
                }
                else
                {
                    item["difference"] = null;
                }
            }

            static bool TryGetDec(JsonNode? n, out decimal val)
            {
                val = 0m;
                if (n is not JsonValue jv) return false;
                if (jv.TryGetValue<decimal>(out val)) return true;
                return jv.TryGetValue<string>(out var s) &&
                       decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out val);
            }
        }

        public void WriteChildExtraProperties(ChildSpec child, ChildRow row, Utf8JsonWriter writer)
        {
            if (child.JsonName != "items") return;
            if (row.Get(child, "countedQuantity") is decimal counted &&
                row.Get(child, "expectedQuantity") is decimal expected)
            {
                writer.WriteString("difference", Math.Round(counted - expected, 4, MidpointRounding.AwayFromZero)
                    .ToString("F4", CultureInfo.InvariantCulture));
            }
            else
            {
                writer.WriteNull("difference");
            }
        }
    }
}
