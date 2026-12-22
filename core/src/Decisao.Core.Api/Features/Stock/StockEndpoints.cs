using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Stock;

/// <summary>
/// Port of api/internal/stock/stock.go: balances, movements, manual adjustments, reversals, lots, and product stock shortcuts.
/// </summary>
public static class StockEndpoints
{
    private const int MaxProductIds = 100;

    public static void MapStockEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/stock").WithTags("Stock");

        group.MapGet("/balances", ListBalancesAsync).WithSummary("List stock balances by product and warehouse");
        group.MapGet("/movements", ListMovementsAsync).WithSummary("List stock kardex movements");
        group.MapPost("/adjustments", CreateAdjustmentAsync).WithSummary("Create a manual stock entry or exit adjustment");
        group.MapPost("/movements/{id:guid}/reverse", ReverseMovementAsync).WithSummary("Reverse a manual stock movement");
        group.MapGet("/lots", ListLotsAsync).WithSummary("List tracked stock lots and serials");
        group.MapGet("/lots/{id:guid}", GetLotAsync).WithSummary("Get stock lot details");
        group.MapGet("/lots/{id:guid}/trace", TraceLotAsync).WithSummary("Trace movements of a stock lot");

        routes.MapGet("/v1/products/{id:guid}/stock", GetProductStockAsync)
            .WithTags("Stock")
            .WithSummary("Get stock balances of a specific product across warehouses");

        routes.MapGet("/v1/products/{id:guid}/movements", GetProductMovementsAsync)
            .WithTags("Stock")
            .WithSummary("Get stock movement history of a specific product");
    }

    private static async Task<IResult> ListBalancesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var warehouseId = ParseOptionalGuid(ctx.Request.Query, "warehouseId");
        var storeId = ParseOptionalGuid(ctx.Request.Query, "storeId");
        var categoryId = ParseOptionalGuid(ctx.Request.Query, "categoryId");
        var productIds = ParseGuidList(ctx.Request.Query, "productId", MaxProductIds);
        var q = (ctx.Request.Query["q"].FirstOrDefault() ?? string.Empty).Trim();
        var belowMin = IsFlagTrue(ctx.Request.Query, "belowMin");
        var nonZero = IsFlagTrue(ctx.Request.Query, "nonZero");

        var (items, total) = await QueryBalancesAsync(
            db, caller, warehouseId, storeId, categoryId, productIds, q, belowMin, nonZero, paging, withCost, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetProductStockAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var exists = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            GenericCrudEngine.ExistsAsync(conn, null, caller.CompanyId, ProductsEndpoints.ProductSpec, id, token), ct);
        if (!exists) throw ProblemException.NotFound();

        var (items, _) = await QueryBalancesAsync(
            db, caller, null, null, null, [id], string.Empty, false, false, null, withCost, ct);

        return Results.Ok(items);
    }

    private static async Task<IResult> ListMovementsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var productId = ParseOptionalGuid(ctx.Request.Query, "productId");
        var warehouseId = ParseOptionalGuid(ctx.Request.Query, "warehouseId");
        var sourceId = ParseOptionalGuid(ctx.Request.Query, "sourceId");
        var reason = (ctx.Request.Query["reason"].FirstOrDefault() ?? string.Empty).Trim();
        var direction = (ctx.Request.Query["direction"].FirstOrDefault() ?? string.Empty).Trim();
        var sourceType = (ctx.Request.Query["sourceType"].FirstOrDefault() ?? string.Empty).Trim();
        var fromDate = ParseOptionalDate(ctx.Request.Query, "dateFrom") ?? ParseOptionalDate(ctx.Request.Query, "from");
        var toDate = ParseOptionalDate(ctx.Request.Query, "dateTo") ?? ParseOptionalDate(ctx.Request.Query, "to");

        var (items, total) = await QueryMovementsAsync(
            db, caller.CompanyId, productId, warehouseId, sourceId, reason, direction, sourceType, fromDate, toDate, null, paging, withCost, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetProductMovementsAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var exists = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            GenericCrudEngine.ExistsAsync(conn, null, caller.CompanyId, ProductsEndpoints.ProductSpec, id, token), ct);
        if (!exists) throw ProblemException.NotFound();

        var warehouseId = ParseOptionalGuid(ctx.Request.Query, "warehouseId");
        var (items, total) = await QueryMovementsAsync(
            db, caller.CompanyId, id, warehouseId, null, string.Empty, string.Empty, string.Empty, null, null, null, paging, withCost, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> CreateAdjustmentAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        JsonObject? body;
        try
        {
            using var sr = new StreamReader(ctx.Request.Body, leaveOpen: true);
            var raw = (await sr.ReadToEndAsync(ct)).Trim();
            if (raw.Length == 0)
                throw ProblemException.Invalid("adjustment", "Corpo da requisição obrigatório.");
            body = JsonNode.Parse(raw) as JsonObject;
        }
        catch (ProblemException) { throw; }
        catch (JsonException)
        {
            throw ProblemException.BadRequest("JSON inválido.");
        }
        if (body is null)
            throw ProblemException.Invalid("adjustment", "Objeto JSON esperado.");

        var errors = new ValidationErrors();
        Guid? warehouseId = null;
        if (body["warehouseId"] is JsonValue wVal && wVal.TryGetValue<string>(out var wStr) && Guid.TryParse(wStr, out var wGuid))
            warehouseId = wGuid;
        else
            errors.Add("warehouseId", "não deve ser nulo");

        var reason = (body["reason"] as JsonValue)?.TryGetValue<string>(out var rStr) == true ? rStr?.Trim() : null;
        if (reason is not ("adjustment" or "loss" or "internal_use" or "initial"))
            errors.Add("reason", "Use adjustment, loss, internal_use ou initial.");

        var itemsArr = body["items"] as JsonArray;
        if (itemsArr is null || itemsArr.Count == 0)
            errors.Add("items", "não deve estar vazio");
        else if (itemsArr.Count > 500)
            errors.Add("items", "tamanho deve ser entre 0 e 500");

        var parsedItems = new List<(int Index, Guid ProductId, string? Direction, decimal? Quantity, decimal? NewQuantity, decimal? UnitCost, string? Notes, JsonNode? LotsNode)>();
        if (itemsArr is not null)
        {
            for (var i = 0; i < itemsArr.Count; i++)
            {
                var path = $"items[{i}]";
                if (itemsArr[i] is not JsonObject itemObj)
                {
                    errors.Add(path, "não deve ser nulo");
                    continue;
                }

                Guid? pid = null;
                if (itemObj["productId"] is JsonValue pVal && pVal.TryGetValue<string>(out var pStr) && Guid.TryParse(pStr, out var pGuid))
                    pid = pGuid;
                else
                    errors.Add($"{path}.productId", "não deve ser nulo");

                string? dir = null;
                if (itemObj["direction"] is JsonValue dVal && dVal.TryGetValue<string>(out var dStr) && !string.IsNullOrWhiteSpace(dStr))
                {
                    dir = dStr.Trim();
                    if (dir is not (StockService.DirectionIn or StockService.DirectionOut))
                        errors.Add($"{path}.direction", "Use 'in' ou 'out'.");
                }

                decimal? qty = null;
                if (TryReadOptionalDecimal(itemObj, "quantity", out var qParsed))
                {
                    qty = qParsed;
                    if (qty.HasValue && qty.Value <= 0m)
                        errors.Add($"{path}.quantity", "deve ser maior que 0");
                }
                else
                {
                    errors.Add($"{path}.quantity", "valor decimal inválido");
                }

                decimal? newQty = null;
                if (TryReadOptionalDecimal(itemObj, "newQuantity", out var nqParsed))
                {
                    newQty = nqParsed;
                    if (newQty.HasValue && newQty.Value < 0m)
                        errors.Add($"{path}.newQuantity", "não pode ser negativo");
                }
                else
                {
                    errors.Add($"{path}.newQuantity", "valor decimal inválido");
                }

                decimal? unitCost = null;
                if (TryReadOptionalDecimal(itemObj, "unitCost", out var ucParsed))
                {
                    unitCost = ucParsed;
                    if (unitCost.HasValue && unitCost.Value < 0m)
                        errors.Add($"{path}.unitCost", "não pode ser negativo");
                }
                else
                {
                    errors.Add($"{path}.unitCost", "valor decimal inválido");
                }

                string? notes = null;
                if (itemObj["notes"] is JsonValue nVal && nVal.TryGetValue<string>(out var nStr))
                {
                    notes = nStr;
                    if (notes.Length > 5000)
                        errors.Add($"{path}.notes", "máximo de 5000 caracteres");
                }

                itemObj.TryGetPropertyValue("lots", out var lotsNode);

                if (pid.HasValue)
                    parsedItems.Add((i, pid.Value, dir, qty, newQty, unitCost, notes, lotsNode));
            }
        }
        errors.ThrowIfAny();

        caller.Require("stock.adjust");

        var adjustmentId = Guid.CreateVersion7();
        var madeIds = new List<Guid>();

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            await StockService.RequireWarehouseAsync(tx, warehouseId, "warehouseId", ct);
            var productMap = await StockService.LoadProductsAsync(tx, parsedItems.Select(p => p.ProductId), ct);

            // Deterministic ordering by ProductId to prevent deadlocks
            var ordered = parsedItems.OrderBy(p => p.ProductId).ThenBy(p => p.Index).ToList();
            var shortages = new Dictionary<string, string[]>(StringComparer.Ordinal);

            foreach (var item in ordered)
            {
                var field = $"items[{item.Index}]";
                if (!productMap.TryGetValue(item.ProductId, out var product))
                    throw ProblemException.Invalid($"{field}.productId", "Produto não encontrado.");
                if (!product.IsStocked)
                    throw ProblemException.Invalid($"{field}.productId", $"{product.Sku} não controla estoque.");

                var direction = reason switch
                {
                    "loss" or "internal_use" => StockService.DirectionOut,
                    "initial" => StockService.DirectionIn,
                    _ => item.Direction ?? string.Empty
                };

                if (!string.IsNullOrEmpty(item.Direction) && !string.IsNullOrEmpty(direction) && item.Direction != direction)
                    throw ProblemException.Invalid($"{field}.direction", $"Este motivo só permite {direction}.");

                var quantity = item.Quantity;
                if (item.NewQuantity.HasValue)
                {
                    var balances = await StockService.LockBalancesAsync(tx, [product.Id], warehouseId!.Value, ct);
                    var currentQty = balances[product.Id].Quantity;
                    var diff = item.NewQuantity.Value - currentQty;
                    if (diff == 0m)
                        continue;

                    var byDiff = diff > 0m ? StockService.DirectionIn : StockService.DirectionOut;
                    if (!string.IsNullOrEmpty(direction) && direction != byDiff)
                        throw ProblemException.Invalid($"{field}.newQuantity", $"Este motivo só permite {direction}.");
                    direction = byDiff;
                    quantity = Math.Abs(diff);
                }
                else if (string.IsNullOrEmpty(direction) || !quantity.HasValue)
                {
                    throw ProblemException.Invalid(field, "Informe newQuantity, ou direction e quantity.");
                }

                var unitCost = item.UnitCost;
                if (!unitCost.HasValue && direction == StockService.DirectionIn)
                {
                    var balances = await StockService.LockBalancesAsync(tx, [product.Id], warehouseId!.Value, ct);
                    var bal = balances[product.Id];
                    unitCost = bal.AverageCost > 0m ? bal.AverageCost : product.CostPrice;
                }

                var lots = StockService.LotsOf(item.LotsNode, $"{field}.lots");
                if (!product.IsTracked && lots.Count > 0)
                    throw ProblemException.Invalid($"{field}.lots", $"{product.Sku} não é rastreado por lote ou série.");

                try
                {
                    var source = new StockMoveSource(reason!, "manual", adjustmentId, null);
                    var line = new StockLine(product.Id, quantity.Value, unitCost, item.Notes, lots);
                    var moved = await StockService.MoveLinesAsync(tx, warehouseId!.Value, direction, source, [line], allowNegative: false, ct);
                    if (moved[0] is not null)
                        madeIds.Add(moved[0]!.MovementId);
                }
                catch (ProblemException ex) when (ex.Code == "insufficient_stock")
                {
                    if (ex.FieldErrors is not null && ex.FieldErrors.Count > 0)
                    {
                        foreach (var (k, v) in ex.FieldErrors)
                            shortages[k.Replace("items[0]", field, StringComparison.Ordinal)] = v;
                    }
                    else
                    {
                        shortages[field] = [ex.Detail];
                    }
                }
                catch (ProblemException ex) when (ex.Status == 422 && ex.FieldErrors is not null)
                {
                    var remapped = new Dictionary<string, string[]>(StringComparer.Ordinal);
                    foreach (var (k, v) in ex.FieldErrors)
                        remapped[k.Replace("items[0]", field, StringComparison.Ordinal)] = v;
                    throw new ProblemException(ex.Status, ex.Code, ex.Title, ex.Detail, remapped);
                }
            }

            if (shortages.Count > 0)
                throw new ProblemException(409, "insufficient_stock", "Estoque insuficiente", "Estoque insuficiente para concluir a operação.", shortages);

            await tx.CommitAsync(ct);
        }

        StockMovementItemResponse[] movements = [];
        if (madeIds.Count > 0)
        {
            var (loaded, _) = await QueryMovementsAsync(
                db, caller.CompanyId, null, null, null, string.Empty, string.Empty, string.Empty, null, null, madeIds.ToArray(), null, caller.Can(ProductsEndpoints.ViewCostPermission), ct);
            var byId = loaded.ToDictionary(m => m.Id);
            movements = madeIds.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
        }

        var responseObj = new JsonObject
        {
            ["id"] = adjustmentId.ToString(),
            ["movements"] = JsonSerializer.SerializeToNode(movements, AppJsonContext.Default.StockMovementItemResponseArray)
        };
        return Results.Json(responseObj, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
    }

    private static bool TryReadOptionalDecimal(JsonObject obj, string key, out decimal? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;
        if (node is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s))
            {
                if (string.IsNullOrWhiteSpace(s)) return true;
                if (decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
                {
                    value = d;
                    return true;
                }
                return false;
            }
            if (v.TryGetValue<decimal>(out var dec))
            {
                value = dec;
                return true;
            }
        }
        return false;
    }

    private static async Task<IResult> ReverseMovementAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.adjust", ct);
        Guid reversalId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            Guid productId, warehouseId;
            string direction, reason;
            decimal quantity, unitCost;
            string? sourceType;
            Guid? sourceId;

            await using (var sel = tx.CreateCommand("""
                select product_id, warehouse_id, direction, reason, quantity, unit_cost, source_type, source_id
                from stock_movement
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
                for update
                """))
            {
                sel.Parameters.AddWithValue(caller.CompanyId);
                sel.Parameters.AddWithValue(id);
                await using var r = await sel.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound();

                productId = r.GetGuid(0);
                warehouseId = r.GetGuid(1);
                direction = r.GetString(2);
                reason = r.GetString(3);
                quantity = r.GetDecimal(4);
                unitCost = r.GetDecimal(5);
                sourceType = r.IsDBNull(6) ? null : r.GetString(6);
                sourceId = r.IsDBNull(7) ? null : r.GetGuid(7);
            }

            if (sourceType != "manual" || reason == "reversal")
                throw ProblemException.Conflict("not_reversible", "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.");

            await using (var check = tx.CreateCommand("select exists (select 1 from stock_movement where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and reversal_of = $2)"))
            {
                check.Parameters.AddWithValue(caller.CompanyId);
                check.Parameters.AddWithValue(id);
                if ((bool)(await check.ExecuteScalarAsync(ct))!)
                    throw ProblemException.Conflict("already_reversed", "Este movimento já foi estornado.");
            }

            var opposite = direction == StockService.DirectionIn ? StockService.DirectionOut : StockService.DirectionIn;
            var movLots = await StockService.LoadMovementLotsAsync(tx, [id], ct);
            var moved = await StockService.MoveLinesAsync(
                tx,
                warehouseId,
                opposite,
                new StockMoveSource("reversal", "manual", sourceId, id, LotsOptional: true),
                [new StockLine(productId, quantity, unitCost, "Estorno", movLots.TryGetValue(id, out var ml) ? ml : null)],
                allowNegative: false,
                ct);

            reversalId = moved[0]!.MovementId;
            await tx.CommitAsync(ct);
        }

        var (items, _) = await QueryMovementsAsync(
            db, caller.CompanyId, null, null, null, string.Empty, string.Empty, string.Empty, null, null, [reversalId], null, caller.Can(ProductsEndpoints.ViewCostPermission), ct);

        return Results.Ok(items[0]);
    }

    private static async Task<IResult> ListLotsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var productId = ParseOptionalGuid(ctx.Request.Query, "productId");
        var warehouseId = ParseOptionalGuid(ctx.Request.Query, "warehouseId");
        var storeId = ParseOptionalGuid(ctx.Request.Query, "storeId");
        var q = (ctx.Request.Query["q"].FirstOrDefault() ?? string.Empty).Trim();
        var code = (ctx.Request.Query["code"].FirstOrDefault() ?? string.Empty).Trim();
        var kind = (ctx.Request.Query["kind"].FirstOrDefault() ?? string.Empty).Trim();
        var inStock = IsFlagTrue(ctx.Request.Query, "inStock");
        var expiresBefore = ParseOptionalDate(ctx.Request.Query, "expiresBefore");
        if (kind.Length > 0 && kind is not ("lot" or "serial"))
            throw ProblemException.BadRequest("Valor inválido no filtro 'kind'.");

        var (items, total) = await QueryLotsAsync(
            db, caller.CompanyId, productId, warehouseId, storeId, q, code, kind, inStock, expiresBefore, null, paging, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Json(items, AppJsonContext.Default.JsonArray);
    }

    private static async Task<IResult> GetLotAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var (items, _) = await QueryLotsAsync(
            db, caller.CompanyId, null, null, null, string.Empty, string.Empty, string.Empty, false, null, [id], null, ct);
        if (items.Count == 0) throw ProblemException.NotFound();
        return Results.Json(items[0]!.AsObject(), AppJsonContext.Default.JsonObject);
    }

    private static async Task<IResult> TraceLotAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var (items, _) = await QueryLotsAsync(
            db, caller.CompanyId, null, null, null, string.Empty, string.Empty, string.Empty, false, null, [id], null, ct);
        if (items.Count == 0) throw ProblemException.NotFound();
        var lot = items[0]!.DeepClone();

        var events = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select m.id, m.occurred_at, m.direction, m.reason, ml.quantity, m.warehouse_id, w.code, w.name,
                       w.store_id, s.name, m.source_type, m.source_id, m.reversal_of, m.notes, m.created_by,
                       coalesce(pr.code, so.code, os.code, st.code, ic.code),
                       case when pr.id is not null then 'supplier' when so.id is not null or os.id is not null then 'customer' end,
                       coalesce(pr.supplier_id, so.customer_id, os.customer_id),
                       coalesce(sp.name, cs.name, so.customer_name, oc.name),
                       coalesce(sp.document, cs.document, so.customer_document, oc.document)
                from stock_movement_lot ml
                join stock_movement m on m.company_uuid = ml.company_uuid and m.id = ml.movement_id
                join active_warehouse w on w.company_uuid = m.company_uuid and w.id = m.warehouse_id
                join active_store s on s.company_uuid = w.company_uuid and s.id = w.store_id
                left join active_purchase_receipt pr on m.source_type = 'purchase_receipt' and pr.company_uuid = m.company_uuid and pr.id = m.source_id
                left join active_partner sp on sp.company_uuid = pr.company_uuid and sp.id = pr.supplier_id
                left join active_sales_order so on m.source_type = 'sales_order' and so.company_uuid = m.company_uuid and so.id = m.source_id
                left join active_partner cs on cs.company_uuid = so.company_uuid and cs.id = so.customer_id
                left join active_service_order os on m.source_type = 'service_order' and os.company_uuid = m.company_uuid and os.id = m.source_id
                left join active_partner oc on oc.company_uuid = os.company_uuid and oc.id = os.customer_id
                left join active_stock_transfer st on m.source_type = 'stock_transfer' and st.company_uuid = m.company_uuid and st.id = m.source_id
                left join active_inventory_count ic on m.source_type = 'inventory_count' and ic.company_uuid = m.company_uuid and ic.id = m.source_id
                where ml.tenant_id = public.core_tenant($1) and ml.company_uuid = public.core_company($1) and ml.lot_id = $2
                order by m.occurred_at, m.id
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                arr.Add((JsonNode)new JsonObject
                {
                    ["movementId"] = r.GetGuid(0).ToString(),
                    ["occurredAt"] = r.GetFieldValue<DateTimeOffset>(1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                    ["direction"] = r.GetString(2),
                    ["reason"] = r.GetString(3),
                    ["quantity"] = FormatScale(r.GetDecimal(4), 4),
                    ["warehouseId"] = r.GetGuid(5).ToString(),
                    ["warehouseCode"] = r.GetString(6),
                    ["warehouseName"] = r.GetString(7),
                    ["storeId"] = r.GetGuid(8).ToString(),
                    ["storeName"] = r.GetString(9),
                    ["sourceType"] = r.IsDBNull(10) ? null : r.GetString(10),
                    ["sourceId"] = r.IsDBNull(11) ? null : r.GetGuid(11).ToString(),
                    ["documentCode"] = r.IsDBNull(15) ? null : r.GetString(15),
                    ["partnerRole"] = r.IsDBNull(16) ? null : r.GetString(16),
                    ["partnerId"] = r.IsDBNull(17) ? null : r.GetGuid(17).ToString(),
                    ["partnerName"] = r.IsDBNull(18) ? null : r.GetString(18),
                    ["partnerDocument"] = r.IsDBNull(19) ? null : r.GetString(19),
                    ["reversalOf"] = r.IsDBNull(12) ? null : r.GetGuid(12).ToString(),
                    ["notes"] = r.IsDBNull(13) ? null : r.GetString(13),
                    ["createdBy"] = r.IsDBNull(14) ? null : r.GetGuid(14).ToString(),
                });
            }
            return arr;
        }, ct);

        return Results.Json(new JsonObject { ["lot"] = lot, ["events"] = events }, AppJsonContext.Default.JsonObject);
    }

    private static async Task<(JsonArray Items, long Total)> QueryLotsAsync(
        DbSession db,
        string tenantId,
        Guid? productId,
        Guid? warehouseId,
        Guid? storeId,
        string q,
        string code,
        string kind,
        bool inStock,
        DateOnly? expiresBefore,
        Guid[]? ids,
        PageRequest? paging,
        CancellationToken ct)
    {
        const string fromSql = " from stock_lot l join active_product p on p.company_uuid = l.company_uuid and p.id = l.product_id";
        return await db.ReadAsync(tenantId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where l.tenant_id = ").BindTenant(tenantId, "l.");
            if (productId.HasValue) where.Push(" and l.product_id = ").Bind(productId.Value);
            if (kind.Length > 0) where.Push(" and l.kind = ").Bind(kind);
            if (code.Length > 0) where.Push(" and l.code = ").Bind(code);
            if (q.Length > 0)
            {
                var pattern = SqlQueryBuilder.SearchPattern(q);
                where.Push(" and (public.search_text(l.code) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.name) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.sku) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.barcode) like public.search_text(").Bind(pattern)
                     .Push(") escape '!')");
            }
            if (expiresBefore.HasValue)
                where.Push(" and l.expiration_date <= ").Bind(expiresBefore.Value);
            if (ids is { Length: > 0 })
                where.Push(" and l.id = any(").Bind(ids).Push(")");
            if (inStock || warehouseId.HasValue || storeId.HasValue)
            {
                where.Push(" and exists (select 1 from stock_lot_balance lb join active_warehouse w on w.company_uuid = lb.company_uuid and w.id = lb.warehouse_id where lb.company_uuid = l.company_uuid and lb.lot_id = l.id");
                if (warehouseId.HasValue) where.Push(" and lb.warehouse_id = ").Bind(warehouseId.Value);
                if (storeId.HasValue) where.Push(" and w.store_id = ").Bind(storeId.Value);
                where.Push(inStock ? " and lb.quantity > 0)" : " and lb.quantity <> 0)");
            }

            await using var countCmd = new NpgsqlCommand("select count(*)" + fromSql + where.Sql, conn);
            foreach (var p in where.Parameters) countCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            var total = (long)(await countCmd.ExecuteScalarAsync(token))!;

            var limitSql = paging.HasValue ? $" offset {paging.Value.Offset} limit {paging.Value.Size}" : string.Empty;
            await using var selCmd = new NpgsqlCommand($"""
                select l.id, l.product_id, p.sku, p.name, p.location, l.kind, l.code, l.expiration_date,
                       l.manufacturing_date, l.created_at
                {fromSql}{where.Sql}
                order by l.expiration_date nulls last, p.name, l.code, l.id{limitSql}
                """, conn);
            foreach (var p in where.Parameters) selCmd.Parameters.AddWithValue(p ?? DBNull.Value);

            var rows = new List<(Guid Id, Guid ProductId, string Sku, string Name, string? Location, string Kind, string Code, DateOnly? Exp, DateOnly? Man, DateTimeOffset CreatedAt)>();
            await using (var r = await selCmd.ExecuteReaderAsync(token))
            {
                while (await r.ReadAsync(token))
                {
                    rows.Add((
                        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
                        r.IsDBNull(4) ? null : r.GetString(4),
                        r.GetString(5), r.GetString(6),
                        r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7),
                        r.IsDBNull(8) ? null : r.GetFieldValue<DateOnly>(8),
                        r.GetFieldValue<DateTimeOffset>(9)));
                }
            }

            var balancesByLot = new Dictionary<Guid, List<(Guid WarehouseId, string Code, string Name, Guid StoreId, string StoreName, decimal Qty)>>();
            if (rows.Count > 0)
            {
                await using var bCmd = new NpgsqlCommand("""
                    select lb.lot_id, lb.warehouse_id, w.code, w.name, w.store_id, s.name, lb.quantity
                    from stock_lot_balance lb
                    join active_warehouse w on w.company_uuid = lb.company_uuid and w.id = lb.warehouse_id
                    join active_store s on s.company_uuid = w.company_uuid and s.id = w.store_id
                    where lb.tenant_id = public.core_tenant($1) and lb.company_uuid = public.core_company($1) and lb.lot_id = any($2) and lb.quantity <> 0
                    order by lb.lot_id, w.code, lb.id
                    """, conn);
                bCmd.Parameters.AddWithValue(tenantId);
                bCmd.Parameters.AddWithValue(rows.Select(x => x.Id).ToArray());
                await using var br = await bCmd.ExecuteReaderAsync(token);
                while (await br.ReadAsync(token))
                {
                    var lid = br.GetGuid(0);
                    if (!balancesByLot.TryGetValue(lid, out var list)) balancesByLot[lid] = list = [];
                    list.Add((br.GetGuid(1), br.GetString(2), br.GetString(3), br.GetGuid(4), br.GetString(5), br.GetDecimal(6)));
                }
            }

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var arr = new JsonArray();
            foreach (var l in rows)
            {
                var qty = 0m;
                var balArr = new JsonArray();
                if (balancesByLot.TryGetValue(l.Id, out var bList))
                {
                    foreach (var b in bList)
                    {
                        qty += b.Qty;
                        balArr.Add((JsonNode)new JsonObject
                        {
                            ["warehouseId"] = b.WarehouseId.ToString(),
                            ["warehouseCode"] = b.Code,
                            ["warehouseName"] = b.Name,
                            ["storeId"] = b.StoreId.ToString(),
                            ["storeName"] = b.StoreName,
                            ["quantity"] = FormatScale(b.Qty, 4)
                        });
                    }
                }
                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = l.Id.ToString(),
                    ["productId"] = l.ProductId.ToString(),
                    ["sku"] = l.Sku,
                    ["name"] = l.Name,
                    ["kind"] = l.Kind,
                    ["code"] = l.Code,
                    ["expirationDate"] = l.Exp?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["manufacturingDate"] = l.Man?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["expired"] = l.Exp.HasValue && l.Exp.Value < today,
                    ["quantity"] = FormatScale(qty, 4),
                    ["location"] = l.Location,
                    ["balances"] = balArr,
                    ["createdAt"] = l.CreatedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
                });
            }

            return (arr, total);
        }, ct);
    }

    private static async Task<(StockBalanceItemResponse[] Items, long Total)> QueryBalancesAsync(
        DbSession db,
        CallerContext caller,
        Guid? warehouseId,
        Guid? storeId,
        Guid? categoryId,
        Guid[] productIds,
        string q,
        bool belowMin,
        bool nonZero,
        PageRequest? paging,
        bool withCost,
        CancellationToken ct)
    {
        const string fromSql = """
            from stock_balance b
            join active_product p on p.company_uuid = b.company_uuid and p.id = b.product_id
            join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
            """;

        return await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where b.tenant_id = ").BindTenant(caller, "b.");
            if (warehouseId.HasValue) where.Push(" and b.warehouse_id = ").Bind(warehouseId.Value);
            if (storeId.HasValue) where.Push(" and w.store_id = ").Bind(storeId.Value);
            if (caller.HasStoreRestriction) where.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            if (productIds.Length > 0) where.Push(" and b.product_id = any(").Bind(productIds).Push(")");
            if (categoryId.HasValue)
            {
                where.Push(" and p.category_id in ");
                ProductsEndpoints.PushSubcategoriesSql(where, caller.CompanyId, categoryId.Value);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = SqlQueryBuilder.SearchPattern(q);
                where.Push(" and (public.search_text(p.name) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.sku) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.barcode) like public.search_text(").Bind(pattern)
                     .Push(") escape '!')");
            }
            if (belowMin) where.Push(" and b.quantity < p.min_stock");
            if (nonZero) where.Push(" and b.quantity <> 0");

            await using var countCmd = new NpgsqlCommand($"select count(*) {fromSql} {where.Sql}", conn);
            foreach (var p in where.Parameters) countCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            var total = (long)(await countCmd.ExecuteScalarAsync(token))!;

            var limitClause = paging.HasValue ? $" offset {paging.Value.Offset} limit {paging.Value.Size}" : string.Empty;
            await using var selCmd = new NpgsqlCommand($"""
                select b.product_id, p.sku, p.name, b.warehouse_id, w.code, w.name, w.store_id,
                       b.quantity, b.reserved_quantity, b.average_cost, p.min_stock, b.last_movement_at
                {fromSql}
                {where.Sql}
                order by p.name, w.code, b.id
                {limitClause}
                """, conn);
            foreach (var p in where.Parameters) selCmd.Parameters.AddWithValue(p ?? DBNull.Value);

            var list = new List<StockBalanceItemResponse>();
            await using var r = await selCmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                var qty = r.GetDecimal(7);
                var reserved = r.GetDecimal(8);
                var avgCost = r.GetDecimal(9);
                var minStock = r.GetDecimal(10);
                list.Add(new StockBalanceItemResponse(
                    r.GetGuid(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetGuid(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.GetGuid(6),
                    FormatScale(qty, 4),
                    FormatScale(reserved, 4),
                    FormatScale(qty - reserved, 4),
                    withCost ? FormatScale(avgCost, 4) : null,
                    FormatScale(minStock, 4),
                    r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)));
            }
            return (list.ToArray(), total);
        }, ct);
    }

    private static async Task<(StockMovementItemResponse[] Items, long Total)> QueryMovementsAsync(
        DbSession db,
        string tenantId,
        Guid? productId,
        Guid? warehouseId,
        Guid? sourceId,
        string reason,
        string direction,
        string sourceType,
        DateOnly? fromDate,
        DateOnly? toDate,
        Guid[]? ids,
        PageRequest? paging,
        bool withCost,
        CancellationToken ct)
    {
        return await db.ReadAsync(tenantId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where m.tenant_id = ").BindTenant(tenantId, "m.");
            if (productId.HasValue) where.Push(" and m.product_id = ").Bind(productId.Value);
            if (warehouseId.HasValue) where.Push(" and m.warehouse_id = ").Bind(warehouseId.Value);
            if (sourceId.HasValue) where.Push(" and m.source_id = ").Bind(sourceId.Value);
            if (!string.IsNullOrEmpty(reason)) where.Push(" and m.reason = ").Bind(reason);
            if (!string.IsNullOrEmpty(direction)) where.Push(" and m.direction = ").Bind(direction);
            if (!string.IsNullOrEmpty(sourceType)) where.Push(" and m.source_type = ").Bind(sourceType);
            if (fromDate.HasValue) where.Push(" and m.occurred_at >= ").Bind(new DateTimeOffset(fromDate.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
            if (toDate.HasValue) where.Push(" and m.occurred_at < ").Bind(new DateTimeOffset(toDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
            if (ids is not null) where.Push(" and m.id = any(").Bind(ids).Push(")");

            await using var countCmd = new NpgsqlCommand($"select count(*) from stock_movement m {where.Sql}", conn);
            foreach (var p in where.Parameters) countCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            var total = (long)(await countCmd.ExecuteScalarAsync(token))!;

            var limitClause = paging.HasValue ? $" offset {paging.Value.Offset} limit {paging.Value.Size}" : string.Empty;
            await using var selCmd = new NpgsqlCommand($"""
                select m.id, m.product_id, p.sku, p.name, m.warehouse_id, w.code, m.direction, m.reason,
                       m.quantity, m.unit_cost, m.total_cost, m.balance_after, m.average_cost_after,
                       m.source_type, m.source_id, m.reversal_of, m.notes, m.occurred_at, m.created_by
                from stock_movement m
                join active_product p on p.company_uuid = m.company_uuid and p.id = m.product_id
                join active_warehouse w on w.company_uuid = m.company_uuid and w.id = m.warehouse_id
                {where.Sql}
                order by m.occurred_at desc, m.id desc
                {limitClause}
                """, conn);
            foreach (var p in where.Parameters) selCmd.Parameters.AddWithValue(p ?? DBNull.Value);

            var rawList = new List<(Guid Id, StockMovementItemResponse Dto)>();
            await using (var r = await selCmd.ExecuteReaderAsync(token))
            {
                while (await r.ReadAsync(token))
                {
                    var mid = r.GetGuid(0);
                    rawList.Add((mid, new StockMovementItemResponse(
                        mid,
                        r.GetGuid(1),
                        r.GetString(2),
                        r.GetString(3),
                        r.GetGuid(4),
                        r.GetString(5),
                        r.GetString(6),
                        r.GetString(7),
                        FormatScale(r.GetDecimal(8), 4),
                        withCost ? FormatScale(r.GetDecimal(9), 4) : null,
                        withCost ? FormatScale(r.GetDecimal(10), 2) : null,
                        FormatScale(r.GetDecimal(11), 4),
                        withCost ? FormatScale(r.GetDecimal(12), 4) : null,
                        r.IsDBNull(13) ? null : r.GetString(13),
                        r.IsDBNull(14) ? null : r.GetGuid(14),
                        r.IsDBNull(15) ? null : r.GetGuid(15),
                        r.IsDBNull(16) ? null : r.GetString(16),
                        r.GetFieldValue<DateTimeOffset>(17).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        r.IsDBNull(18) ? null : r.GetGuid(18),
                        [])));
                }
            }

            if (rawList.Count == 0)
                return ([], total);

            var lotMap = await LoadMovementLotsAsync(conn, tenantId, rawList.Select(x => x.Id).ToArray(), token);
            var finalItems = rawList.Select(x =>
                lotMap.TryGetValue(x.Id, out var lots) ? x.Dto with { Lots = [.. lots] } : x.Dto).ToArray();

            return (finalItems, total);
        }, ct);
    }

    private static async Task<Dictionary<Guid, List<StockMovementLotItem>>> LoadMovementLotsAsync(NpgsqlConnection conn, string tenantId, Guid[] movementIds, CancellationToken ct)
    {
        var map = new Dictionary<Guid, List<StockMovementLotItem>>();
        await using var cmd = new NpgsqlCommand("""
            select ml.movement_id, ml.lot_id, l.code, ml.quantity
            from stock_movement_lot ml
            join stock_lot l on l.company_uuid = ml.company_uuid and l.id = ml.lot_id
            where ml.tenant_id = public.core_tenant($1) and ml.company_uuid = public.core_company($1) and ml.movement_id = any($2)
            order by ml.movement_id, l.code
            """, conn);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(movementIds);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var mid = r.GetGuid(0);
            if (!map.TryGetValue(mid, out var list)) map[mid] = list = [];
            list.Add(new StockMovementLotItem(r.GetGuid(1), r.GetString(2), FormatScale(r.GetDecimal(3), 4)));
        }
        return map;
    }

    private static Guid? ParseOptionalGuid(IQueryCollection q, string name)
    {
        var raw = q[name].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Guid.TryParse(raw.Trim(), out var id))
            throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
        return id;
    }

    private static Guid[] ParseGuidList(IQueryCollection q, string name, int max)
    {
        if (!q.TryGetValue(name, out var values) || values.Count == 0) return [];
        var list = new List<Guid>(values.Count);
        foreach (var raw in values)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!Guid.TryParse(raw.Trim(), out var id))
                throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
            list.Add(id);
            if (list.Count > max)
                throw ProblemException.BadRequest($"Máximo de {max} valores em '{name}'.");
        }
        return [.. list];
    }

    private static DateOnly? ParseOptionalDate(IQueryCollection q, string name)
    {
        var raw = q[name].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.BadRequest($"Valor inválido no filtro '{name}'.");
        return d;
    }

    private static bool IsFlagTrue(IQueryCollection q, string name) =>
        string.Equals(q[name].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase);

    private static string FormatScale(decimal value, int places) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero).ToString("F" + places, CultureInfo.InvariantCulture);
}
