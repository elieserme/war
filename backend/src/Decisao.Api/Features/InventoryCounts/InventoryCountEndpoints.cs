using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.ProductCategories;
using Decisao.Api.Features.Stock;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.InventoryCounts;

public sealed class ListInventoryCounts : ListEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class ExportInventoryCounts : ExportEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class CountInventoryCounts : CountEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class InventoryCountTrash : TrashEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class GetInventoryCount : GetEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class CreateInventoryCount : CreateEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class PutInventoryCount : PutEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class DeleteInventoryCount : DeleteEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class InventoryCountRevisions : RevisionsEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;
public sealed class RestoreInventoryCount : RestoreEndpoint<InventoryCountResource, InventoryCount, InventoryCountRequest, InventoryCountResponse>;

/// <summary>POST /v1/inventory-counts/{id}/start: the snapshot of the balances, open → counting</summary>
public sealed class StartInventoryCount : EndpointWithoutRequest<InventoryCountResponse>
{
    private static readonly InventoryCountResource Resource = new();

    public override void Configure()
    {
        Post("/v1/inventory-counts/{recordId}/start");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "inventory_count",
        "stock.inventory", async (context, count) =>
        {
            if (count.Status != "open")
            {
                throw DocumentNumbers.InvalidStatus(count.Status, "iniciar");
            }
            var db = context.Db;
            await context.Services.GetRequiredService<StockService>().RequireWarehouse(count.WarehouseId, "warehouseId");
            List<Guid> products;
            if (count.Scope == "selected")
            {
                products = count.Items.Select(i => i.ProductId).ToList();
            }
            else
            {
                var query = new Infrastructure.Persistence.SqlText("select id from product where tenant_id = ").Value(db.CurrentTenantId)
                    .Append($" and controls_stock and active and tracking = {Stock.Tracking.None}");
                if (count.Scope == "category")
                {
                    var tree = (await ProductCategoryResource.Subtree(db.Sql, count.CategoryId!.Value)).ToArray();
                    query.Append($" and category_id = any({tree})");
                }
                products = await db.Sql.Rows(query.Push(" order by name"), r => r.GetGuid(0));
            }
            var balances = await InventoryCountResource.Balances(db, count.WarehouseId);
            var items = products.Select(product =>
            {
                var item = count.Items.FirstOrDefault(i => i.ProductId == product) ?? new InventoryCountItem { Id = Ids.New(), ProductId = product };
                item.ExpectedQuantity = balances.GetValueOrDefault(product, 0.0000m);
                return item;
            }).ToList();
            count.Items.Clear();
            count.Items.AddRange(items);
            count.Status = "counting";
            count.StartedAt = Clock.Now();
        }, ct), ct);
}

/// <summary>PUT /v1/inventory-counts/{id}/items: the counts; a product out of the snapshot (found on the shelf) joins with its current balance</summary>
public sealed class CountInventoryItems : Endpoint<CountsRequest, InventoryCountResponse>
{
    private static readonly InventoryCountResource Resource = new();

    public override void Configure()
    {
        Put("/v1/inventory-counts/{recordId}/items");
    }

    public override async Task HandleAsync(CountsRequest request, CancellationToken ct) => await Send.OkAsync(await this.Act(Resource,
        "inventory_count", "stock.inventory", async (context, count) =>
        {
            if (count.Status != "counting")
            {
                throw DocumentNumbers.InvalidStatus(count.Status, "contar");
            }
            var stock = context.Services.GetRequiredService<StockService>();
            var lines = request.Items!.Select(l => l!).ToList();
            for (var i = 0; i < lines.Count; i++)
            {
                var product = lines[i].ProductId!.Value;
                var item = count.Items.FirstOrDefault(x => x.ProductId == product);
                if (item is null)
                {
                    var field = $"items[{i}].productId";
                    var found = await stock.Product(product) ?? throw Problem.Invalid(field, "Produto não encontrado.").ToException();
                    if (!found.ControlsStock)
                    {
                        throw Problem.Invalid(field, found.Sku + " não controla estoque.").ToException();
                    }
                    var balances = await InventoryCountResource.Balances(context.Db, count.WarehouseId);
                    item = new InventoryCountItem { Id = Ids.New(), ProductId = product, ExpectedQuantity = balances.GetValueOrDefault(product, 0.0000m) };
                    count.Items.Add(item);
                }
                item.CountedQuantity = StockService.Scale(lines[i].CountedQuantity!.Value, 4);
                item.CountedBy = context.Caller.UserId;
                item.CountedAt = Clock.Now();
            }
        }, ct), ct);
}

/// <summary>POST /v1/inventory-counts/{id}/close: adjusts the differences, counting → closed; items not counted are left as they are</summary>
public sealed class CloseInventoryCount : EndpointWithoutRequest<InventoryCountResponse>
{
    private static readonly InventoryCountResource Resource = new();

    public override void Configure()
    {
        Post("/v1/inventory-counts/{recordId}/close");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "inventory_count",
        "stock.inventory", async (context, count) =>
        {
            if (count.Status != "counting")
            {
                throw DocumentNumbers.InvalidStatus(count.Status, "fechar");
            }
            var ins = new List<StockLine>();
            var outs = new List<StockLine>();
            foreach (var item in count.Items)
            {
                if (item is not { CountedQuantity: { } counted, ExpectedQuantity: { } expected } || counted == expected)
                {
                    continue;
                }
                (counted > expected ? ins : outs).Add(new StockLine(item.ProductId, Math.Abs(counted - expected)));
            }
            var stock = context.Services.GetRequiredService<StockService>();
            var source = StockSource.Of("inventory", "inventory_count", count.Id);
            // The count is the truth: it may take the balance below zero
            await stock.MoveLines(count.WarehouseId, StockService.In, source, ins, true);
            await stock.MoveLines(count.WarehouseId, StockService.Out, source, outs, true);
            count.Status = "closed";
            count.ClosedAt = Clock.Now();
        }, ct), ct);
}

/// <summary>POST /v1/inventory-counts/{id}/cancel: open or counting → cancelled</summary>
public sealed class CancelInventoryCount : EndpointWithoutRequest<InventoryCountResponse>
{
    private static readonly InventoryCountResource Resource = new();

    public override void Configure()
    {
        Post("/v1/inventory-counts/{recordId}/cancel");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "inventory_count",
        "stock.inventory", (_, count) =>
        {
            if (count.Status is not ("open" or "counting"))
            {
                throw DocumentNumbers.InvalidStatus(count.Status, "cancelar");
            }
            count.Status = "cancelled";
            return Task.CompletedTask;
        }, ct), ct);
}
