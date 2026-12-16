using System.Globalization;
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
        var fromDate = ParseOptionalDate(ctx.Request.Query, "from");
        var toDate = ParseOptionalDate(ctx.Request.Query, "to");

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

    private static async Task<IResult> CreateAdjustmentAsync(HttpContext ctx, StockAdjustmentRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.adjust", ct);

        var errors = new ValidationErrors();
        if (req.ProductId is null) errors.Add("productId", "não deve ser nulo");
        if (req.WarehouseId is null) errors.Add("warehouseId", "não deve ser nulo");
        if (req.Direction is not (StockService.DirectionIn or StockService.DirectionOut))
            errors.Add("direction", "Use 'in' ou 'out'.");
        if (req.Quantity is null || req.Quantity <= 0m)
            errors.Add("quantity", "A quantidade deve ser maior que zero.");
        if (req.UnitCost.HasValue && req.UnitCost.Value < 0m)
            errors.Add("unitCost", "O custo unitário não pode ser negativo.");
        errors.ThrowIfAny();

        var reason = string.IsNullOrWhiteSpace(req.Reason) ? "adjustment" : req.Reason.Trim();
        Guid movementId;

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await StockService.RequireWarehouseAsync(tx, req.WarehouseId, "warehouseId", ct);
            var productMap = await StockService.LoadProductsAsync(tx, [req.ProductId!.Value], ct);
            if (!productMap.TryGetValue(req.ProductId.Value, out var product))
                throw ProblemException.Invalid("productId", "Produto não encontrado.");
            if (!product.IsStocked)
                throw ProblemException.Invalid("productId", $"{product.Sku} não controla estoque.");

            var source = new StockMoveSource(reason, "manual", null, null);
            var line = new StockLine(req.ProductId.Value, req.Quantity!.Value, req.UnitCost, req.Notes);
            var moved = await StockService.MoveLinesAsync(tx, req.WarehouseId!.Value, req.Direction, source, [line], allowNegative: false, ct);
            movementId = moved[0]!.MovementId;
            await tx.CommitAsync(ct);
        }

        var (items, _) = await QueryMovementsAsync(
            db, caller.CompanyId, null, null, null, string.Empty, string.Empty, string.Empty, null, null, [movementId], null, caller.Can(ProductsEndpoints.ViewCostPermission), ct);

        return Results.Json(items[0], AppJsonContext.Default.StockMovementItemResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ReverseMovementAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.adjust", ct);
        Guid reversalId;

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            Guid productId, warehouseId;
            string direction, reason;
            decimal quantity, unitCost;
            string? sourceType;
            Guid? sourceId;

            await using (var sel = tx.CreateCommand("""
                select product_id, warehouse_id, direction, reason, quantity, unit_cost, source_type, source_id
                from stock_movement
                where tenant_id = $1 and id = $2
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

            await using (var check = tx.CreateCommand("select exists (select 1 from stock_movement where tenant_id = $1 and reversal_of = $2)"))
            {
                check.Parameters.AddWithValue(caller.CompanyId);
                check.Parameters.AddWithValue(id);
                if ((bool)(await check.ExecuteScalarAsync(ct))!)
                    throw ProblemException.Conflict("already_reversed", "Este movimento já foi estornado.");
            }

            var opposite = direction == StockService.DirectionIn ? StockService.DirectionOut : StockService.DirectionIn;
            var moved = await StockService.MoveLinesAsync(
                tx,
                warehouseId,
                opposite,
                new StockMoveSource("reversal", "manual", sourceId, id),
                [new StockLine(productId, quantity, unitCost, "Estorno")],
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

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where l.tenant_id = ").Bind(caller.CompanyId);
            if (productId.HasValue) where.Push(" and l.product_id = ").Bind(productId.Value);

            var countQb = new SqlQueryBuilder("select count(*) from stock_lot l").Push(where.Sql);
            await using var countCmd = new NpgsqlCommand(countQb.Sql, conn);
            foreach (var p in where.Parameters) countCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            var count = (long)(await countCmd.ExecuteScalarAsync(token))!;

            var balSub = warehouseId.HasValue
                ? "coalesce((select sum(lb.quantity) from stock_lot_balance lb where lb.tenant_id = l.tenant_id and lb.lot_id = l.id and lb.warehouse_id = " + $"${where.Parameters.Count + 1}), 0)"
                : "coalesce((select sum(lb.quantity) from stock_lot_balance lb where lb.tenant_id = l.tenant_id and lb.lot_id = l.id), 0)";

            var selQb = new SqlQueryBuilder($"""
                select l.id, l.product_id, p.sku, p.name, l.code, l.kind, l.manufactured_at, l.expires_at, {balSub}
                from stock_lot l
                join product p on p.tenant_id = l.tenant_id and p.id = l.product_id
                """).Push(where.Sql).Push($" order by l.expires_at asc nulls last, l.code, l.id offset {paging.Offset} limit {paging.Size}");

            await using var selCmd = new NpgsqlCommand(selQb.Sql, conn);
            foreach (var p in where.Parameters) selCmd.Parameters.AddWithValue(p ?? DBNull.Value);
            if (warehouseId.HasValue) selCmd.Parameters.AddWithValue(warehouseId.Value);

            var list = new List<StockLotItemResponse>();
            await using var r = await selCmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                list.Add(new StockLotItemResponse(
                    r.GetGuid(0),
                    r.GetGuid(1),
                    r.GetString(2),
                    r.GetString(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    FormatScale(r.GetDecimal(8), 4)));
            }
            return (list.ToArray(), count);
        }, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetLotAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var item = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select l.id, l.product_id, p.sku, p.name, l.code, l.kind, l.manufactured_at, l.expires_at,
                       coalesce((select sum(lb.quantity) from stock_lot_balance lb where lb.tenant_id = l.tenant_id and lb.lot_id = l.id), 0)
                from stock_lot l
                join product p on p.tenant_id = l.tenant_id and p.id = l.product_id
                where l.tenant_id = $1 and l.id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) return null;
            return new StockLotItemResponse(
                r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
                r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                FormatScale(r.GetDecimal(8), 4));
        }, ct);

        return item is null ? throw ProblemException.NotFound() : Results.Ok(item);
    }

    private static async Task<IResult> TraceLotAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var movementIds = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var existsCmd = new NpgsqlCommand("select exists (select 1 from stock_lot where tenant_id = $1 and id = $2)", conn);
            existsCmd.Parameters.AddWithValue(caller.CompanyId);
            existsCmd.Parameters.AddWithValue(id);
            if (!(bool)(await existsCmd.ExecuteScalarAsync(token))!)
                throw ProblemException.NotFound();

            await using var cmd = new NpgsqlCommand("select movement_id from stock_movement_lot where tenant_id = $1 and lot_id = $2", conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            var ids = new List<Guid>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) ids.Add(r.GetGuid(0));
            return ids.ToArray();
        }, ct);

        if (movementIds.Length == 0)
            return Results.Ok(Array.Empty<StockMovementItemResponse>());

        var (items, _) = await QueryMovementsAsync(
            db, caller.CompanyId, null, null, null, string.Empty, string.Empty, string.Empty, null, null, movementIds, null, withCost, ct);
        return Results.Ok(items);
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
            join product p on p.tenant_id = b.tenant_id and p.id = b.product_id
            join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id
            """;

        return await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where b.tenant_id = ").Bind(caller.CompanyId);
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
            var where = new SqlQueryBuilder(" where m.tenant_id = ").Bind(tenantId);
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
                join product p on p.tenant_id = m.tenant_id and p.id = m.product_id
                join warehouse w on w.tenant_id = m.tenant_id and w.id = m.warehouse_id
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
            join stock_lot l on l.tenant_id = ml.tenant_id and l.id = ml.lot_id
            where ml.tenant_id = $1 and ml.movement_id = any($2)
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
