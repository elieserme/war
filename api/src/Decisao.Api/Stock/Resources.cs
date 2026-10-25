using Decisao.Api.Core;
using Decisao.Api.Registers;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Stock;

public sealed class WarehouseResource : Resource<Warehouse>
{
    protected override string Permission => "warehouses";

    protected override IReadOnlyList<string> SearchFields => ["Code", "Name"];

    // The store exists; a new default replaces the previous one of the store
    protected override async Task Validate(Warehouse entity, Warehouse? existing)
    {
        if (!await Db.Set<Store>().AnyAsync(s => s.Id == entity.StoreId))
        {
            throw Problem.Validation("storeId", "Loja não encontrada.");
        }
        if (existing is not null && existing.IsDefault && !entity.IsDefault)
        {
            throw Problem.Validation("isDefault", "A loja precisa de um depósito padrão: marque outro como padrão.");
        }
        if (entity.IsDefault)
        {
            foreach (var other in await Records.Where(w => w.StoreId == entity.StoreId && w.IsDefault).ToListAsync())
            {
                if (other.Id != entity.Id)
                {
                    other.IsDefault = false;
                }
            }
            // The partial unique index sees the old default unset first
            await Db.SaveChangesAsync();
        }
    }

    // Never the default, nor one with stock; one with movements is kept by the FKs (409)
    protected override async Task BeforeDelete(Warehouse existing)
    {
        if (existing.IsDefault)
        {
            throw Problem.Conflict("default_warehouse", "O depósito padrão da loja não pode ser excluído.");
        }
        if (await Db.Set<StockBalance>().AnyAsync(b => b.WarehouseId == existing.Id && b.Quantity != 0))
        {
            throw Problem.Conflict("warehouse_not_empty", "O depósito ainda tem saldo de estoque.");
        }
    }
}

/// <summary>Balances, movements and manual adjustments of the stock (04 §6); every change goes through StockService</summary>
public sealed class StockEndpoints : ApiEndpoint
{
    public const string ViewCost = "products.view_cost";

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/stock").WithTags("Stock");
        group.On<StockEndpoints>("GET", "/balances", e => e.Balances())
            .WithQuery("warehouseId", "storeId", "productId", "categoryId", "q", "belowMin", "nonZero")
            .ProducesPage<StockQueries.BalanceView>();
        group.On<StockEndpoints>("GET", "/movements", e => e.Movements())
            .WithQuery("productId", "warehouseId", "reason", "direction", "sourceType", "sourceId", "dateFrom", "dateTo")
            .ProducesPage<StockQueries.MovementView>();
        group.On<StockEndpoints>("POST", "/adjustments", e => e.Adjust()).AcceptsJson<Adjustment>()
            .Produces<AdjustmentResult>(StatusCodes.Status201Created).ProducesConflict();
        group.On<StockEndpoints>("POST", "/movements/{id}/reverse", e => e.Reverse())
            .ProducesTransition<StockQueries.MovementView>();
    }

    // Balance of each product in each warehouse, by product name
    private async Task<IResult> Balances()
    {
        await Require("stock.read");
        var (page, size) = Pages.Of(Http.Request);
        var categoryId = QueryGuid("categoryId");
        var filter = new StockQueries.BalanceFilter(QueryGuid("warehouseId"), QueryGuid("storeId"), QueryGuid("productId"),
            categoryId is { } category ? await Categories.WithSubcategories(Db, category) : null, Query("q"),
            QueryBool("belowMin"), QueryBool("nonZero"));
        var result = await new StockQueries(Db).Balances(filter, page, size, await Can(ViewCost));
        return Pages.Response(Http, result.Items, page, size, result.Total);
    }

    // Stock movements, newest first
    private async Task<IResult> Movements()
    {
        await Require("stock.read");
        var (page, size) = Pages.Of(Http.Request);
        var filter = new StockQueries.MovementFilter(QueryGuid("productId"), QueryGuid("warehouseId"), Query("reason"),
            Query("direction"), Query("sourceType"), QueryGuid("sourceId"), QueryDate("dateFrom"), QueryDate("dateTo"));
        var result = await new StockQueries(Db).Movements(filter, page, size, await Can(ViewCost));
        return Pages.Response(Http, result.Items, page, size, result.Total);
    }

    public sealed class AdjustmentItem
    {
        [NotNull]
        public Guid? ProductId { get; set; }

        [Pattern("in|out")]
        public string? Direction { get; set; }

        [DecimalMin("0", false)]
        public decimal? Quantity { get; set; }

        [DecimalMin("0")]
        public decimal? NewQuantity { get; set; }

        [DecimalMin("0")]
        public decimal? UnitCost { get; set; }

        [Size(max: 5000)]
        public string? Notes { get; set; }
    }

    public sealed class Adjustment
    {
        [NotNull]
        public Guid? WarehouseId { get; set; }

        [NotNull, Pattern("adjustment|loss|internal_use|initial")]
        public string? Reason { get; set; }

        [NotEmpty, Size(max: 500), Valid(ElementsNotNull = true)]
        public List<AdjustmentItem?>? Items { get; set; }
    }

    public sealed record AdjustmentResult(Guid Id, List<StockQueries.MovementView> Movements);

    /// <summary>
    /// Manual adjustment: newQuantity moves the difference to the current balance; otherwise
    /// direction and quantity (loss and internal_use only go out, initial only in). The
    /// movements share the id of the adjustment as sourceId (sourceType manual).
    /// </summary>
    private async Task<IResult> Adjust()
    {
        var adjustment = await Required<Adjustment>("adjustment");
        await Require("stock.adjust");
        var id = Ids.New();
        var stock = new StockService(Db);
        var made = await InTransaction(async () =>
        {
            await stock.RequireWarehouse(adjustment.WarehouseId, "warehouseId");
            var items = adjustment.Items!;
            var order = Enumerable.Range(0, items.Count).OrderBy(i => items[i]!.ProductId).ToList();
            var movements = new List<StockMovement>();
            var shortages = new Dictionary<string, List<string>>();
            foreach (var i in order)
            {
                if (await AdjustOne(stock, adjustment, items[i]!, i, id, shortages) is { } movement)
                {
                    movements.Add(movement);
                }
            }
            if (shortages.Count > 0)
            {
                throw StockService.Insufficient(shortages);
            }
            return movements.Select(m => m.Id).ToList();
        });
        return Core.Http.Json(new AdjustmentResult(id, await Views(made)), 201);
    }

    private static async Task<StockMovement?> AdjustOne(StockService stock, Adjustment adjustment, AdjustmentItem item, int index,
        Guid id, Dictionary<string, List<string>> shortages)
    {
        var field = $"items[{index}]";
        var product = await stock.ProductOf(item.ProductId!.Value)
            ?? throw Problem.Validation(field + ".productId", "Produto não encontrado.");
        if (!product.ControlsStock)
        {
            throw Problem.Validation(field + ".productId", product.Sku + " não controla estoque.");
        }
        var direction = adjustment.Reason switch
        {
            "loss" or "internal_use" => StockMovement.Out,
            "initial" => StockMovement.In,
            _ => item.Direction,
        };
        if (item.Direction is not null && item.Direction != direction)
        {
            throw Problem.Validation(field + ".direction", $"Este motivo só permite {direction}.");
        }
        var quantity = item.Quantity;
        if (item.NewQuantity is { } newQuantity)
        {
            var balance = await stock.LockBalance(product.Id, adjustment.WarehouseId!.Value);
            var difference = newQuantity - balance.Quantity;
            if (difference == 0)
            {
                return null;
            }
            var byDifference = difference > 0 ? StockMovement.In : StockMovement.Out;
            if (direction is not null && direction != byDifference)
            {
                throw Problem.Validation(field + ".newQuantity", $"Este motivo só permite {direction}.");
            }
            direction = byDifference;
            quantity = Math.Abs(difference);
        }
        else if (direction is null || quantity is null)
        {
            throw Problem.Validation(field, "Informe newQuantity, ou direction e quantity.");
        }
        var unitCost = item.UnitCost;
        if (unitCost is null && direction == StockMovement.In)
        {
            var average = (await stock.LockBalance(product.Id, adjustment.WarehouseId!.Value)).AverageCost;
            unitCost = average > 0 ? average : product.CostPrice;
        }
        try
        {
            return (await stock.Move(adjustment.WarehouseId!.Value, direction,
                StockService.Source.Of(adjustment.Reason!, "manual", id),
                [new StockService.Line(product.Id, quantity, unitCost, item.Notes)], false))[0];
        }
        catch (Problem e) when (e.Code == "insufficient_stock")
        {
            shortages[field] = e.Errors!.Values.First();
            return null;
        }
    }

    // Reverses a manual movement with the opposite one (reason reversal), once
    private async Task<IResult> Reverse()
    {
        var id = PathId();
        await Require("stock.adjust");
        var stock = new StockService(Db);
        var reversal = await InTransaction(async () =>
        {
            var original = await Db.Set<StockMovement>().FirstOrDefaultAsync(m => m.Id == id) ?? throw Problem.NotFound();
            if (original.SourceType != "manual" || original.Reason == "reversal")
            {
                throw Problem.Conflict("not_reversible",
                    "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.");
            }
            if (await Db.Set<StockMovement>().AnyAsync(m => m.ReversalOf == id))
            {
                throw Problem.Conflict("already_reversed", "Este movimento já foi estornado.");
            }
            var direction = original.Direction == StockMovement.In ? StockMovement.Out : StockMovement.In;
            var movement = (await stock.Move(original.WarehouseId, direction,
                new StockService.Source("reversal", "manual", original.SourceId, original.Id),
                [new StockService.Line(original.ProductId, original.Quantity, original.UnitCost, "Estorno")], false))[0]!;
            return movement.Id;
        });
        return Core.Http.Json((await Views([reversal]))[0]);
    }

    private async Task<List<StockQueries.MovementView>> Views(List<Guid> ids) =>
        await new StockQueries(Db).Movements(ids, await Can(ViewCost));
}

/// <summary>
/// Transfers between warehouses (04 §6): every action needs stock.transfer. Completing it
/// moves the stock out of the origin at its average cost and into the destination with
/// that cost (04 §11.2).
/// </summary>
public sealed class StockTransferResource : DocumentResource<StockTransfer>
{
    public const string Guard = "stock.transfer";

    protected override string Permission => "stock";

    protected override string PermissionFor(string action) => Guard;

    protected override IReadOnlyList<string> SearchFields => ["Code", "Notes"];

    protected override string StatusOf(StockTransfer entity) => entity.Status!;

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<StockTransferResource>("POST", "/{id}/complete", r => r.Complete()).ProducesTransition<StockTransfer>();
        group.On<StockTransferResource>("POST", "/{id}/cancel", r => r.Cancel()).ProducesTransition<StockTransfer>();
    }

    protected override async Task KeepReadOnly(StockTransfer entity, StockTransfer? existing)
    {
        if (existing is not null)
        {
            entity.Number = existing.Number;
            entity.Code = existing.Code;
            entity.Status = existing.Status;
            entity.CompletedAt = existing.CompletedAt;
        }
        else if (entity.Number is null)
        {
            var next = await Db.NextNumber("stock_transfer");
            entity.Number = next.Number;
            entity.Code = next.Code;
            entity.Status = "draft";
            entity.CompletedAt = null;
        }
    }

    protected override async Task ValidateDocument(StockTransfer entity, StockTransfer? existing)
    {
        var stock = new StockService(Db);
        await stock.RequireWarehouse(entity.FromWarehouseId, "fromWarehouseId");
        await stock.RequireWarehouse(entity.ToWarehouseId, "toWarehouseId");
        if (entity.FromWarehouseId == entity.ToWarehouseId)
        {
            throw Problem.Validation("toWarehouseId", "O destino deve ser outro depósito.");
        }
        var products = new HashSet<Guid>();
        for (var i = 0; i < entity.Items.Count; i++)
        {
            var item = entity.Items[i];
            var product = await stock.ProductOf(item.ProductId!.Value);
            if (product is null || !product.ControlsStock)
            {
                throw Problem.Validation($"items[{i}].productId",
                    product is null ? "Produto não encontrado." : product.Sku + " não controla estoque.");
            }
            if (!products.Add(item.ProductId.Value))
            {
                throw Problem.Validation($"items[{i}].productId", "Produto repetido na transferência.");
            }
        }
    }

    // Move the stock: draft → completed
    private Task<IResult> Complete() => Transition(Guard, async transfer =>
    {
        if (transfer.Status != "draft")
        {
            throw Problem.InvalidStatus(transfer.Status!, "concluir");
        }
        var stock = new StockService(Db);
        await stock.RequireWarehouse(transfer.FromWarehouseId, "fromWarehouseId");
        await stock.RequireWarehouse(transfer.ToWarehouseId, "toWarehouseId");
        var lines = transfer.Items.Select(i => new StockService.Line(i.ProductId!.Value, i.Quantity)).ToList();
        var outs = await stock.Move(transfer.FromWarehouseId!.Value, StockMovement.Out,
            StockService.Source.Of("transfer_out", "stock_transfer", transfer.Id), lines, false);
        // The destination gets the cost the origin had
        var ins = lines.Select((line, i) => line with { UnitCost = outs[i]?.UnitCost }).ToList();
        await stock.Move(transfer.ToWarehouseId!.Value, StockMovement.In,
            StockService.Source.Of("transfer_in", "stock_transfer", transfer.Id), ins, false);
        transfer.Status = "completed";
        transfer.CompletedAt = Clock.Now();
    });

    // Cancel a draft: draft → cancelled
    private Task<IResult> Cancel() => Transition(Guard, transfer =>
    {
        if (transfer.Status != "draft")
        {
            throw Problem.InvalidStatus(transfer.Status!, "cancelar");
        }
        transfer.Status = "cancelled";
    });
}

/// <summary>
/// Inventory counts (04 §6, §11.2), all under stock.inventory: start takes the snapshot of
/// the balances, PUT /items records the counts, close moves each difference (reason
/// inventory, at the current average cost).
/// </summary>
public sealed class InventoryCountResource : DocumentResource<InventoryCount>
{
    public const string Guard = "stock.inventory";

    protected override string Permission => "inventory";

    protected override string PermissionFor(string action) => Guard;

    protected override IReadOnlyList<string> SearchFields => ["Code", "Notes"];

    protected override string StatusOf(InventoryCount entity) => entity.Status!;

    protected override ISet<string> EditableStatuses => new HashSet<string> { "open" };

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<InventoryCountResource>("POST", "/{id}/start", r => r.Start()).ProducesTransition<InventoryCount>();
        group.On<InventoryCountResource>("PUT", "/{id}/items", r => r.CountItems()).AcceptsJson<Counts>()
            .ProducesTransition<InventoryCount>();
        group.On<InventoryCountResource>("POST", "/{id}/close", r => r.Close()).ProducesTransition<InventoryCount>();
        group.On<InventoryCountResource>("POST", "/{id}/cancel", r => r.Cancel()).ProducesTransition<InventoryCount>();
    }

    protected override async Task KeepReadOnly(InventoryCount entity, InventoryCount? existing)
    {
        if (existing is not null)
        {
            entity.Number = existing.Number;
            entity.Code = existing.Code;
            entity.Status = existing.Status;
            entity.StartedAt = existing.StartedAt;
            entity.ClosedAt = existing.ClosedAt;
        }
        else if (entity.Number is null)
        {
            var next = await Db.NextNumber("inventory_count");
            entity.Number = next.Number;
            entity.Code = next.Code;
            entity.Status = "open";
            entity.StartedAt = null;
            entity.ClosedAt = null;
        }
        // Nothing is counted before the count starts
        foreach (var item in entity.Items)
        {
            item.ExpectedQuantity = null;
            item.CountedQuantity = null;
            item.CountedBy = null;
            item.CountedAt = null;
        }
    }

    protected override async Task ValidateDocument(InventoryCount entity, InventoryCount? existing)
    {
        var stock = new StockService(Db);
        await stock.RequireWarehouse(entity.WarehouseId, "warehouseId");
        if (entity.Scope == "category"
                && (entity.CategoryId is not { } category || !await Db.Set<ProductCategory>().AnyAsync(c => c.Id == category)))
        {
            throw Problem.Validation("categoryId", "Informe uma categoria existente.");
        }
        if (entity.Scope == "selected" ? entity.Items.Count == 0 : entity.Items.Count > 0)
        {
            throw Problem.Validation("items", entity.Scope == "selected"
                ? "Informe os produtos da contagem."
                : "Os itens vêm dos saldos ao iniciar a contagem.");
        }
        var products = new HashSet<Guid>();
        for (var i = 0; i < entity.Items.Count; i++)
        {
            var product = await stock.ProductOf(entity.Items[i].ProductId!.Value);
            if (product is null || !product.ControlsStock)
            {
                throw Problem.Validation($"items[{i}].productId",
                    product is null ? "Produto não encontrado." : product.Sku + " não controla estoque.");
            }
            if (!products.Add(product.Id))
            {
                throw Problem.Validation($"items[{i}].productId", "Produto repetido na contagem.");
            }
        }
    }

    // Snapshot of the balances: open → counting
    private Task<IResult> Start() => Transition(Guard, async count =>
    {
        if (count.Status != "open")
        {
            throw Problem.InvalidStatus(count.Status!, "iniciar");
        }
        await new StockService(Db).RequireWarehouse(count.WarehouseId, "warehouseId");
        var active = Db.Set<Product>().Where(p => p.ControlsStock && p.Active);
        List<Guid> products;
        switch (count.Scope)
        {
            case "selected":
                products = count.Items.Select(i => i.ProductId!.Value).ToList();
                break;
            case "category":
                var categories = await Categories.WithSubcategories(Db, count.CategoryId!.Value);
                products = await active.Where(p => p.CategoryId != null && categories.Contains(p.CategoryId.Value))
                    .OrderBy(p => p.Name).Select(p => p.Id).ToListAsync();
                break;
            default:
                products = await active.OrderBy(p => p.Name).Select(p => p.Id).ToListAsync();
                break;
        }
        var balances = await Balances(count.WarehouseId!.Value);
        var current = count.Items.ToDictionary(i => i.ProductId!.Value);
        var items = new List<InventoryCountItem>();
        foreach (var productId in products)
        {
            var item = current.GetValueOrDefault(productId) ?? new InventoryCountItem { Id = Ids.New() };
            item.ProductId = productId;
            item.ExpectedQuantity = balances.GetValueOrDefault(productId, 0m.ToScale(4));
            items.Add(item);
        }
        foreach (var removed in count.Items.Except(items).ToList())
        {
            Db.Remove(removed);
        }
        count.Items.Clear();
        count.Items.AddRange(items);
        count.Status = "counting";
        count.StartedAt = Clock.Now();
    });

    public sealed class CountLine
    {
        [NotNull]
        public Guid? ProductId { get; set; }

        [NotNull, DecimalMin("0")]
        public decimal? CountedQuantity { get; set; }
    }

    public sealed class Counts
    {
        [NotEmpty, Valid(ElementsNotNull = true)]
        public List<CountLine?>? Items { get; set; }
    }

    // A product out of the snapshot (e.g. found on the shelf) joins the count with its current balance
    private async Task<IResult> CountItems()
    {
        var counts = await Required<Counts>("counts");
        return await Transition(Guard, async count =>
        {
            if (count.Status != "counting")
            {
                throw Problem.InvalidStatus(count.Status!, "contar");
            }
            var items = count.Items.ToDictionary(i => i.ProductId!.Value);
            var now = Clock.Now();
            var stock = new StockService(Db);
            for (var i = 0; i < counts.Items!.Count; i++)
            {
                var each = counts.Items[i]!;
                if (!items.TryGetValue(each.ProductId!.Value, out var item))
                {
                    var product = await stock.ProductOf(each.ProductId.Value);
                    if (product is null || !product.ControlsStock)
                    {
                        throw Problem.Validation($"items[{i}].productId",
                            product is null ? "Produto não encontrado." : product.Sku + " não controla estoque.");
                    }
                    item = new InventoryCountItem
                    {
                        Id = Ids.New(),
                        ProductId = product.Id,
                        ExpectedQuantity = (await Balances(count.WarehouseId!.Value)).GetValueOrDefault(product.Id, 0m.ToScale(4)),
                    };
                    count.Items.Add(item);
                    items[product.Id] = item;
                }
                item.CountedQuantity = each.CountedQuantity;
                item.CountedBy = UserId;
                item.CountedAt = now;
            }
        });
    }

    // Adjust the differences: counting → closed; items not counted are left as they are
    private Task<IResult> Close() => Transition(Guard, async count =>
    {
        if (count.Status != "counting")
        {
            throw Problem.InvalidStatus(count.Status!, "fechar");
        }
        var ins = new List<StockService.Line>();
        var outs = new List<StockService.Line>();
        foreach (var item in count.Items)
        {
            if (item.Difference is not { } difference || difference == 0)
            {
                continue;
            }
            (difference > 0 ? ins : outs).Add(new StockService.Line(item.ProductId!.Value, Math.Abs(difference)));
        }
        var source = StockService.Source.Of("inventory", "inventory_count", count.Id);
        var stock = new StockService(Db);
        // The count is the truth: it may take the balance below zero
        await stock.Move(count.WarehouseId!.Value, StockMovement.In, source, ins, true);
        await stock.Move(count.WarehouseId!.Value, StockMovement.Out, source, outs, true);
        count.Status = "closed";
        count.ClosedAt = Clock.Now();
    });

    // open or counting → cancelled
    private Task<IResult> Cancel() => Transition(Guard, count =>
    {
        if (count.Status != "open" && count.Status != "counting")
        {
            throw Problem.InvalidStatus(count.Status!, "cancelar");
        }
        count.Status = "cancelled";
    });

    private async Task<Dictionary<Guid, decimal>> Balances(Guid warehouseId) => await Db.Set<StockBalance>()
        .Where(b => b.WarehouseId == warehouseId).ToDictionaryAsync(b => b.ProductId, b => b.Quantity);
}
