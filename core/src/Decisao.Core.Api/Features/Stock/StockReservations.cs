using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Stock;

internal static class StockReservations
{
    internal static void Map(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/stock/reservations").WithTags("StockReservations");
        group.MapGet("", ListAsync).WithSummary("List stock reservations by status").Produces<JsonArray>();
        group.MapPost("", CreateAsync).WithSummary("Reserve available stock independently of orders").Produces<JsonObject>(201);
        group.MapPost("/{id:guid}/consume", ConsumeAsync).WithSummary("Consume reserved stock once").Produces<JsonObject>();
    }

    private static string Qty(decimal value) => value.ToString("F4", CultureInfo.InvariantCulture);

    private static async Task<IResult> ListAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.adjust", ct);
        var status = ctx.Request.Query["status"].FirstOrDefault() ?? "active";
        if (status is not ("active" or "consumed")) throw ProblemException.Invalid("status", "Estado inválido.");
        int Page(string key, int fallback) => !ctx.Request.Query.ContainsKey(key) ? fallback :
            int.TryParse(ctx.Request.Query[key], out var n) && n >= 0 ? n : throw ProblemException.Invalid(key, "Página inválida.");
        int page = Page("page", 0), size = Page("size", 20);
        if (size is < 1 or > 100) throw ProblemException.Invalid("size", "Tamanho inválido.");
        var result = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select r.body from stock_reservation r join warehouse w
                  on (w.tenant_id,w.company_uuid,w.id)=(r.tenant_id,r.company_uuid,r.warehouse_id)
                where r.tenant_id=$1 and r.company_uuid=$2 and r.status=$3 and r.deleted_at is null
                  and w.deleted_at is null and ($4 or w.store_id=any($5))
                order by r.created_at desc,r.id desc limit $6 offset $7
                """, conn);
            OperationReceipt.Scope(cmd, caller);
            cmd.Parameters.AddWithValue(status);
            cmd.Parameters.AddWithValue(!caller.HasStoreRestriction);
            cmd.Parameters.AddWithValue(caller.Access.StoreIds);
            cmd.Parameters.AddWithValue(size);
            cmd.Parameters.AddWithValue((long)page * size);
            var docs = new JsonArray();
            await using var reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) docs.Add(JsonNode.Parse(reader.GetString(0)));
            return docs;
        }, ct);
        return Results.Text(result.ToJsonString(), "application/json");
    }

    private static async Task<IResult> CreateAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.adjust", ct);
        var body = await GenericCrudEngine.ReadJsonObjectAsync(ctx, ct);
        var warehouse = OperationReceipt.Id(body, "warehouseId");
        var id = OperationReceipt.Id(body);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await StockDocumentsEndpoints.CheckWarehouseAsync(tx, caller, warehouse, ct);
        var receipt = new OperationReceipt(caller, id, "reserve", id, body);
        if (await receipt.ReplayAsync(tx, ct) is { } previous) return previous;
        var lines = new List<StockLine>();
        var items = new JsonArray();
        var products = new HashSet<Guid>();
        foreach (var item in OperationReceipt.Lines(body))
        {
            var product = OperationReceipt.Id(item, "productId");
            var quantity = OperationReceipt.Number(item, "quantity");
            if (quantity <= 0 || !products.Add(product) || item["variantId"] != null)
                throw ProblemException.Invalid("items", "Quantidade inválida ou item duplicado.");
            lines.Add(new(product, quantity, Lots: StockService.LotsOf(item["lots"], "lots")));
            items.Add((JsonNode)new JsonObject { ["productId"] = product.ToString(), ["quantity"] = Qty(quantity),
                ["remaining"] = Qty(quantity), ["consumed"] = Qty(0), ["pendingLots"] = JsonNode.Parse(StockService.LotsJson(lines[^1].Lots!)) });
        }
        var catalog = await StockService.LoadProductsAsync(tx, products, ct);
        foreach (var line in lines)
        {
            if (!catalog.TryGetValue(line.ProductId, out var product) || !product.IsStocked)
                throw ProblemException.Invalid("items", "Produto sem controle de estoque.");
            StockService.CheckLots(product, line.Quantity, line.Lots!, true, "lots");
        }
        var balances = await StockService.LockBalancesAsync(tx, products, warehouse, ct);
        await ReservedLots.CheckAsync(tx, warehouse, lines, true, ct);
        foreach (var line in lines)
        {
            if (balances[line.ProductId].Available < line.Quantity)
                throw ProblemException.Conflict("insufficient_stock", "Estoque disponível insuficiente.");
        }
        await StockService.ReserveAsync(tx, warehouse, lines, ct);
        var result = new JsonObject { ["id"] = id.ToString(), ["code"] = $"RES-{id:N}", ["status"] = "active",
            ["warehouseId"] = warehouse.ToString(), ["items"] = items };
        await using var cmd = tx.CreateCommand("""
            insert into stock_reservation(tenant_id,company_uuid,id,warehouse_id,status,body,created_at)
            values ($1,$2,$3,$4,'active',$5::jsonb,$6)
            """);
        OperationReceipt.Scope(cmd, caller);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(warehouse);
        cmd.Parameters.AddWithValue(result.ToJsonString());
        cmd.Parameters.AddWithValue(tx.Now);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.AuditAsync("StockReservation", id, AuditRevType.Create, result.ToJsonString(), ct);
        return await receipt.FinishAsync(tx, result, ct, 201);
    }

    private static async Task<IResult> ConsumeAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.adjust", ct);
        var body = await GenericCrudEngine.ReadJsonObjectAsync(ctx, ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var read = tx.CreateCommand("""
            select body from stock_reservation where tenant_id=$1 and company_uuid=$2 and id=$3 and deleted_at is null for update
            """);
        OperationReceipt.Scope(read, caller);
        read.Parameters.AddWithValue(id);
        var json = await read.ExecuteScalarAsync(ct) as string ?? throw ProblemException.NotFound();
        var result = JsonNode.Parse(json)!.AsObject();
        var warehouse = OperationReceipt.Id(result, "warehouseId");
        await StockDocumentsEndpoints.CheckWarehouseAsync(tx, caller, warehouse, ct);
        var receipt = new OperationReceipt(caller, OperationReceipt.Id(body), "consume", id, body);
        if (await receipt.ReplayAsync(tx, ct) is { } previous) return previous;
        var lines = new List<StockLine>();
        var items = OperationReceipt.Lines(result).ToDictionary(i => OperationReceipt.Id(i, "productId"));
        var seen = new HashSet<Guid>();
        foreach (var item in OperationReceipt.Lines(body))
        {
            var product = OperationReceipt.Id(item, "productId");
            if (!items.TryGetValue(product, out var line) || !seen.Add(product) || item["variantId"] != null)
                throw ProblemException.Invalid("productId", "Item inválido ou duplicado.");
            var remaining = OperationReceipt.Number(line, "remaining");
            var quantity = OperationReceipt.Number(item, "quantity");
            if (quantity <= 0 || quantity > remaining || OperationReceipt.Number(item, "expectedPending") != remaining)
                throw ProblemException.Conflict("pending_changed", "Saldo da reserva alterado.");
            line["remaining"] = Qty(remaining - quantity);
            line["consumed"] = Qty(OperationReceipt.Number(line, "consumed") + quantity);
            var pending = StockService.LotsOf(line["pendingLots"], "pendingLots");
            var lots = StockDocumentsEndpoints.Slice(pending, 0, quantity);
            var rest = StockDocumentsEndpoints.Slice(pending, quantity, remaining - quantity);
            line["pendingLots"] = JsonNode.Parse(StockService.LotsJson(rest));
            lines.Add(new(product, quantity, Lots: lots));
        }
        var balances = await StockService.LockBalancesAsync(tx, seen, warehouse, ct);
        if (lines.Any(l => balances[l.ProductId].Reserved < l.Quantity || balances[l.ProductId].Quantity < l.Quantity))
            throw ProblemException.Conflict("insufficient_stock", "Confira os saldos reservados.");
        var status = items.Values.All(i => OperationReceipt.Number(i, "remaining") == 0) ? "consumed" : "active";
        result["status"] = status;
        await using var save = tx.CreateCommand("""
            update stock_reservation set status=$4,body=$5::jsonb
            where tenant_id=$1 and company_uuid=$2 and id=$3 and deleted_at is null
            """);
        OperationReceipt.Scope(save, caller);
        save.Parameters.AddWithValue(id);
        save.Parameters.AddWithValue(status);
        save.Parameters.AddWithValue(result.ToJsonString());
        await save.ExecuteNonQueryAsync(ct);
        await StockService.ReleaseAsync(tx, warehouse, lines, ct);
        var moved = await StockService.MoveLinesAsync(tx, warehouse, StockService.DirectionOut,
            new("internal_use", "stock_reservation", id), lines, false, ct);
        if (moved.Any(m => m == null)) throw ProblemException.Conflict("product_changed", "Confira o produto.");
        await tx.AuditAsync("StockReservation", id, AuditRevType.Update, result.ToJsonString(), ct);
        return await receipt.FinishAsync(tx, result, ct);
    }
}
