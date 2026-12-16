using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Stock;
using Decisao.Api.Features.StockTransfers;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.InventoryCounts;

/// <summary>Inventory counts (04 §6): one permission (stock.inventory) for every action</summary>
public sealed class InventoryCountResource : CrudResource<InventoryCount, InventoryCountRequest, InventoryCountResponse>
{
    public override string Route => "/v1/inventory-counts";
    public override string Entity => "InventoryCount";
    public override string Permission => "inventory";
    public override string? Guard => "stock.inventory";
    public override IReadOnlyList<string> Search => ["code", "notes"];

    protected override IEnumerable<ResourceField<InventoryCount>> ListFields =>
    [
        ResourceField<InventoryCount>.Of("number", e => e.Number),
        ResourceField<InventoryCount>.Of("code", e => e.Code),
        ResourceField<InventoryCount>.Of("warehouseId", e => e.WarehouseId),
        ResourceField<InventoryCount>.Of("scope", e => e.Scope),
        ResourceField<InventoryCount>.Of("categoryId", e => e.CategoryId),
        ResourceField<InventoryCount>.Of("status", e => e.Status),
        ResourceField<InventoryCount>.Of("startedAt", e => e.StartedAt),
        ResourceField<InventoryCount>.Of("closedAt", e => e.ClosedAt),
        ResourceField<InventoryCount>.Of("notes", e => e.Notes),
    ];

    public override IQueryable<InventoryCount> Query(AppDbContext db) => db.InventoryCounts.Include(c => c.Items.OrderBy(i => i.Id));

    public override Task Load(Sql sql, IReadOnlyList<InventoryCount> records, CancellationToken ct) =>
        sql.Children(records, e => e.Items, nameof(InventoryCountItem.InventoryCountId), c => c.InventoryCountId, "t.id", ct);

    public override Task SaveChildren(Sql sql, InventoryCount record, InventoryCount? stored, CancellationToken ct) =>
        sql.SaveChildren(stored?.Items, record.Items, c => c.InventoryCountId = record.Id, ct);

    public override InventoryCountResponse ToResponse(InventoryCount e) => new(e.Id, e.Number, e.Code, e.WarehouseId, e.Scope,
        e.CategoryId, e.Status, e.StartedAt, e.ClosedAt, e.Notes,
        e.Items.OrderBy(i => i.Id).Select(i => new InventoryCountItemResponse(i.Id, i.ProductId, i.ExpectedQuantity, i.CountedQuantity,
            i.CountedBy, i.CountedAt, i.CountedQuantity - i.ExpectedQuantity)).ToList());

    public override InventoryCountRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<InventoryCountRequest>())!;
        request.RestoredNumber = (long?)data["number"];
        request.RestoredCode = (string?)data["code"];
        return request;
    }

    public override void Apply(InventoryCountRequest r, InventoryCount e, CrudContext context)
    {
        e.WarehouseId = r.WarehouseId!.Value;
        e.Scope = r.Scope!;
        e.CategoryId = r.CategoryId;
        e.Notes = r.Notes;
        Children.Replace(e.Items, r.Items, (row, i) => i.ProductId = row.ProductId!.Value);
    }

    public override async Task Validate(CrudContext context, InventoryCountRequest request, InventoryCount record,
        InventoryCount? existing)
    {
        var db = context.Db;
        var stock = context.Services.GetRequiredService<StockService>();
        if (existing is not null)
        {
            DocumentNumbers.RequireEditable(existing.Status, "open");
        }
        else
        {
            (record.Number, record.Code) = request is { RestoredNumber: { } n, RestoredCode: { } c }
                ? (n, c)
                : await DocumentNumbers.Next(db, "inventory_count");
            record.Status = "open";
            record.StartedAt = record.ClosedAt = null;
        }
        // Nothing is counted before the count starts
        foreach (var item in record.Items)
        {
            item.ExpectedQuantity = item.CountedQuantity = null;
            item.CountedBy = null;
            item.CountedAt = null;
        }
        await stock.RequireWarehouse(record.WarehouseId, "warehouseId");
        if (record.Scope == "category"
            && !(record.CategoryId is { } category && await db.Sql.Exists<ProductCategory>($"t.id = {category}")))
        {
            throw Problem.Invalid("categoryId", "Informe uma categoria existente.").ToException();
        }
        var selected = record.Scope == "selected";
        if (selected == (record.Items.Count == 0))
        {
            throw Problem.Invalid("items", selected ? "Informe os produtos da contagem." : "Os itens vêm dos saldos ao iniciar a contagem.")
                .ToException();
        }
        await StockTransferResource.CheckItems(stock, record.Items.Select(i => i.ProductId).ToList(), "contagem");
    }

    public override Task BeforeDelete(CrudContext context, InventoryCount record)
    {
        DocumentNumbers.RequireEditable(record.Status, "open");
        return Task.CompletedTask;
    }

    /// <summary>The quantity of each product in the warehouse</summary>
    public static async Task<Dictionary<Guid, decimal>> Balances(AppDbContext db, Guid warehouse) =>
        (await db.Sql.Rows($"select product_id, quantity from stock_balance where tenant_id = {db.CurrentTenantId} and warehouse_id = {warehouse}",
            r => (Product: r.GetGuid(0), Quantity: r.GetDecimal(1)))).ToDictionary(b => b.Product, b => b.Quantity);
}
