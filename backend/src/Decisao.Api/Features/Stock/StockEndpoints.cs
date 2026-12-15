using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Products;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Stock;

/// <summary>GET /v1/stock/balances: the balance of each product in each warehouse, by product name</summary>
public sealed class ListBalances(AppDbContext db) : EndpointWithoutRequest<List<BalanceResponse>>
{
    public override void Configure()
    {
        Get("/v1/stock/balances");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller("stock.read");
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var query = await StockViews.Balances(db, BalanceFilter.Of(parameters));
        var total = await query.LongCountAsync(ct);
        var rows = await query.Skip(page * size).Take(size).ToListAsync(ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        var withCost = caller.Can(ProductResource.ViewCost);
        await Send.OkAsync(rows.Select(r => StockViews.View(r, withCost)).ToList(), ct);
    }
}

/// <summary>GET /v1/stock/movements: newest first</summary>
public sealed class ListMovements(AppDbContext db) : EndpointWithoutRequest<List<MovementResponse>>
{
    public override void Configure()
    {
        Get("/v1/stock/movements");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller("stock.read");
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var query = StockViews.Movements(db, MovementFilter.Of(parameters));
        var total = await query.LongCountAsync(ct);
        var rows = await query.Skip(page * size).Take(size).ToListAsync(ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        var withCost = caller.Can(ProductResource.ViewCost);
        await Send.OkAsync(await StockViews.Views(db, rows, withCost, ct), ct);
    }
}

/// <summary>GET /v1/products/{id}/stock: the balance of the product in each warehouse</summary>
public sealed class ProductStock(AppDbContext db) : Endpoint<RecordPath, List<BalanceResponse>>
{
    public override void Configure()
    {
        Get("/v1/products/{recordId}/stock");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var id = Ids.FromPath(path.RecordId);
        var caller = await this.Caller("stock.read");
        if (!await db.Products.AnyAsync(p => p.Id == id, ct))
        {
            throw Problem.NotFound().ToException();
        }
        var rows = await (await StockViews.Balances(db, new BalanceFilter { Product = id })).ToListAsync(ct);
        var withCost = caller.Can(ProductResource.ViewCost);
        await Send.OkAsync(rows.Select(r => StockViews.View(r, withCost)).ToList(), ct);
    }
}

/// <summary>GET /v1/products/{id}/movements: the kardex of the product, newest first</summary>
public sealed class ProductMovements(AppDbContext db) : Endpoint<RecordPath, List<MovementResponse>>
{
    public override void Configure()
    {
        Get("/v1/products/{recordId}/movements");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var id = Ids.FromPath(path.RecordId);
        var caller = await this.Caller("stock.read");
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var filter = MovementFilter.Of(parameters, id);
        filter = new MovementFilter
        {
            Product = id, Warehouse = filter.Warehouse, Reason = filter.Reason, From = filter.From, To = filter.To,
        };
        if (!await db.Products.AnyAsync(p => p.Id == id, ct))
        {
            throw Problem.NotFound().ToException();
        }
        var query = StockViews.Movements(db, filter);
        var total = await query.LongCountAsync(ct);
        var rows = await query.Skip(page * size).Take(size).ToListAsync(ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        var withCost = caller.Can(ProductResource.ViewCost);
        await Send.OkAsync(await StockViews.Views(db, rows, withCost, ct), ct);
    }
}

/// <summary>POST /v1/stock/adjustments: a manual adjustment; its movements share its id as sourceId (sourceType manual)</summary>
public sealed class Adjust(AppDbContext db, Writes writes, StockService stock) : Endpoint<AdjustmentRequest, AdjustmentResponse>
{
    public override void Configure()
    {
        Post("/v1/stock/adjustments");
    }

    public override async Task HandleAsync(AdjustmentRequest a, CancellationToken ct)
    {
        var caller = await this.Caller("stock.adjust");
        var id = Ids.New();
        var items = a.Items!.Select(i => i!).ToList();
        var made = new List<Guid>();
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            await stock.RequireWarehouse(a.WarehouseId, "warehouseId");
            var shortages = new Dictionary<string, List<string>>();
            foreach (var i in Enumerable.Range(0, items.Count).OrderBy(i => items[i].ProductId!.Value.ToString(), StringComparer.Ordinal))
            {
                try
                {
                    if (await AdjustOne(a.Reason!, a.WarehouseId!.Value, items[i], i, id) is { } moved)
                    {
                        made.Add(moved);
                    }
                }
                catch (ProblemException e) when (e.Problem.Code == "insufficient_stock")
                {
                    shortages[$"items[{i}]"] = e.Problem.Errors!.Values.First();
                }
            }
            if (shortages.Count > 0)
            {
                throw StockService.Insufficient(shortages);
            }
            await write.Commit(ct);
        }
        var movements = await StockViews.Of(db, made, caller.Can(ProductResource.ViewCost), ct);
        await Send.ResponseAsync(new AdjustmentResponse(id, movements), 201, ct);
    }

    private async Task<Guid?> AdjustOne(string reason, Guid warehouse, AdjustmentItem item, int index, Guid id)
    {
        var field = $"items[{index}]";
        var product = await stock.Product(item.ProductId!.Value)
            ?? throw Problem.Invalid(field + ".productId", "Produto não encontrado.").ToException();
        if (!product.ControlsStock)
        {
            throw Problem.Invalid(field + ".productId", product.Sku + " não controla estoque.").ToException();
        }
        var direction = reason switch
        {
            "loss" or "internal_use" => StockService.Out,
            "initial" => StockService.In,
            _ => item.Direction ?? "",
        };
        if (item.Direction is { } given && direction != "" && given != direction)
        {
            throw Problem.Invalid(field + ".direction", "Este motivo só permite " + direction + ".").ToException();
        }
        var quantity = item.Quantity;
        if (item.NewQuantity is { } target)
        {
            var balance = await stock.LockBalance(product.Id, warehouse);
            var difference = target - balance.Quantity;
            if (difference == 0)
            {
                return null;
            }
            var byDifference = difference > 0 ? StockService.In : StockService.Out;
            if (direction != "" && direction != byDifference)
            {
                throw Problem.Invalid(field + ".newQuantity", "Este motivo só permite " + direction + ".").ToException();
            }
            direction = byDifference;
            quantity = Math.Abs(difference);
        }
        else if (direction == "" || quantity is null)
        {
            throw Problem.Invalid(field, "Informe newQuantity, ou direction e quantity.").ToException();
        }
        var unitCost = item.UnitCost;
        if (unitCost is null && direction == StockService.In)
        {
            var balance = await stock.LockBalance(product.Id, warehouse);
            unitCost = balance.AverageCost > 0 ? balance.AverageCost : product.CostPrice;
        }
        var lots = Lots.Of(item.Lots, field + ".lots");
        if (!product.Tracked && lots.Count > 0)
        {
            throw Problem.Invalid(field + ".lots", product.Sku + " não é rastreado por lote ou série.").ToException();
        }
        var moved = await stock.MoveLines(warehouse, direction, StockSource.Of(reason, "manual", id),
            [new StockLine(product.Id, quantity, unitCost, item.Notes, lots)], false, index);
        return moved[0]?.Id;
    }
}

/// <summary>POST /v1/stock/movements/{id}/reverse: a manual movement, with the opposite one (reason reversal), once</summary>
public sealed class ReverseMovement(AppDbContext db, Writes writes, StockService stock) : Endpoint<RecordPath, MovementResponse>
{
    public override void Configure()
    {
        Post("/v1/stock/movements/{recordId}/reverse");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var id = Ids.FromPath(path.RecordId);
        var caller = await this.Caller("stock.adjust");
        Moved? moved;
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            // One reversal at a time: the second one finds the first
            await Locks.Row(db, "stock_movement", id, ct);
            var m = await db.StockMovements.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw Problem.NotFound().ToException();
            if (m.SourceType != "manual" || m.Reason == "reversal")
            {
                throw Problem.Conflict("not_reversible",
                    "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.").ToException();
            }
            if (await db.StockMovements.AnyAsync(x => x.ReversalOf == id, ct))
            {
                throw Problem.Conflict("already_reversed", "Este movimento já foi estornado.").ToException();
            }
            var opposite = m.Direction == StockService.In ? StockService.Out : StockService.In;
            var lots = await stock.MovementLots([id]);
            moved = (await stock.MoveLines(m.WarehouseId, opposite, new StockSource("reversal", "manual", m.SourceId, id) { LotsOptional = true },
                [new StockLine(m.ProductId, m.Quantity, m.UnitCost, "Estorno", lots.GetValueOrDefault(id))], false))[0];
            await write.Commit(ct);
        }
        var views = await StockViews.Of(db, moved is null ? [] : [moved.Id], caller.Can(ProductResource.ViewCost), ct);
        if (views.Count == 0)
        {
            throw Problem.NotFound().ToException();
        }
        await Send.OkAsync(views[^1], ct);
    }
}
