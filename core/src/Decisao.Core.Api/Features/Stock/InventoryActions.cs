using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockDocumentsEndpoints
{
    private static async Task<IResult> StartInventoryAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, InventoryGuard, ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, InventorySpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "open")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "iniciar");

        var count = existing.Clone();
        await CheckWarehouseAsync(tx, caller, count.GetGuid("warehouseId")!.Value, ct);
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
            var qb = new SqlQueryBuilder("select id from active_product where tenant_id = ").BindTenant(caller)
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

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, InventorySpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        if (status != "counting")
            throw GenericCrudEngine.InvalidDocumentStatus(status, "contar");

        var count = existing.Clone();
        await CheckWarehouseAsync(tx, caller, count.GetGuid("warehouseId")!.Value, ct);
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
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, InventorySpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var status = existing.GetString("status") ?? string.Empty;
        var approval = ctx.Request.Path.Value!.TrimEnd('/').EndsWith("/approve", StringComparison.OrdinalIgnoreCase);
        if (approval) caller.Require("stock.adjust");
        if (existing.GetBool("blind") != approval || status != (approval ? "pending_approval" : "counting"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "fechar");
        await CheckWarehouseAsync(tx, caller, existing.GetGuid("warehouseId")!.Value, ct);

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
        var allProducts = count.Children[0].Select(r => (Guid)r.Get(childSpec, "productId")!).ToArray();
        var balances = await StockService.LockBalancesAsync(tx, allProducts, warehouseId, ct);
        if (approval)
            foreach (var row in count.Children[0])
                if (row.Get(childSpec, "productId") is Guid product && balances.TryGetValue(product, out var balance) &&
                    (decimal)row.Get(childSpec, "expectedQuantity")! != balance.Quantity)
                    throw ProblemException.Conflict("stock_changed", "Saldo alterado. Revise a contagem.");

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
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, InventorySpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        await CheckWarehouseAsync(tx, caller, existing.GetGuid("warehouseId")!.Value, ct);
        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("open" or "counting" or "pending_approval"))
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
        await using var cmd = tx.CreateCommand("select product_id, quantity from stock_balance where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and warehouse_id = $2");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(warehouseId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            map[r.GetGuid(0)] = r.GetDecimal(1);
        return map;
    }
}
