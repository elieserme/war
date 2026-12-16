using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Stock;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.StockTransfers;

/// <summary>Transfers between warehouses (04 §6): one permission (stock.transfer) for every action</summary>
public sealed class StockTransferResource : CrudResource<StockTransfer, StockTransferRequest, StockTransferResponse>
{
    public override string Route => "/v1/stock/transfers";
    public override string Entity => "StockTransfer";
    public override string Permission => "stock";
    public override string? Guard => "stock.transfer";
    public override IReadOnlyList<string> Search => ["code", "notes"];

    protected override IEnumerable<ResourceField<StockTransfer>> ListFields =>
    [
        ResourceField<StockTransfer>.Of("number", e => e.Number),
        ResourceField<StockTransfer>.Of("code", e => e.Code),
        ResourceField<StockTransfer>.Of("fromWarehouseId", e => e.FromWarehouseId),
        ResourceField<StockTransfer>.Of("toWarehouseId", e => e.ToWarehouseId),
        ResourceField<StockTransfer>.Of("status", e => e.Status),
        ResourceField<StockTransfer>.Of("completedAt", e => e.CompletedAt),
        ResourceField<StockTransfer>.Of("notes", e => e.Notes),
    ];

    public override IQueryable<StockTransfer> Query(AppDbContext db) => db.StockTransfers.Include(t => t.Items.OrderBy(i => i.Id));

    public override Task Load(Sql sql, IReadOnlyList<StockTransfer> records, CancellationToken ct) =>
        sql.Children(records, e => e.Items, nameof(StockTransferItem.TransferId), c => c.TransferId, "t.id", ct);

    public override Task SaveChildren(Sql sql, StockTransfer record, StockTransfer? stored, CancellationToken ct) =>
        sql.SaveChildren(stored?.Items, record.Items, c => c.TransferId = record.Id, ct);

    public override StockTransferResponse ToResponse(StockTransfer e) => new(e.Id, e.Number, e.Code, e.FromWarehouseId, e.ToWarehouseId,
        e.Status, e.CompletedAt, e.Notes, e.Items.OrderBy(i => i.Id).Select(i => new StockTransferItemResponse(i.Id, i.ProductId, i.Quantity, Lots.Views(i.Lots))).ToList());

    public override StockTransferRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<StockTransferRequest>())!;
        request.RestoredNumber = (long?)data["number"];
        request.RestoredCode = (string?)data["code"];
        return request;
    }

    public override void Apply(StockTransferRequest r, StockTransfer e, CrudContext context)
    {
        e.FromWarehouseId = r.FromWarehouseId!.Value;
        e.ToWarehouseId = r.ToWarehouseId!.Value;
        e.Notes = r.Notes;
        Children.Replace(e.Items, r.Items, (row, i) =>
        {
            i.ProductId = row.ProductId!.Value;
            i.Quantity = StockService.Scale(row.Quantity!.Value, 4);
            i.Lots = Lots.Raw(row.Lots);
        });
    }

    public override async Task Validate(CrudContext context, StockTransferRequest request, StockTransfer record, StockTransfer? existing)
    {
        var stock = context.Services.GetRequiredService<StockService>();
        if (existing is not null)
        {
            DocumentNumbers.RequireEditable(existing.Status, "draft");
        }
        else
        {
            (record.Number, record.Code) = request is { RestoredNumber: { } n, RestoredCode: { } c }
                ? (n, c)
                : await DocumentNumbers.Next(context.Db, "stock_transfer");
            record.Status = "draft";
            record.CompletedAt = null;
        }
        await stock.RequireWarehouse(record.FromWarehouseId, "fromWarehouseId");
        await stock.RequireWarehouse(record.ToWarehouseId, "toWarehouseId");
        if (record.FromWarehouseId == record.ToWarehouseId)
        {
            throw Problem.Invalid("toWarehouseId", "O destino deve ser outro depósito.").ToException();
        }
        await CheckItems(stock, record.Items.Select(i => i.ProductId).ToList(), "transferência");
        await stock.CheckItemLots(record.Items, i => i.ProductId, i => i.Quantity, i => i.Lots, (i, lots) => i.Lots = lots, false);
    }

    /// <summary>
    /// 422 unless the product of each item controls stock and is not repeated; a count takes no
    /// product tracked by lot or serial (its stock is counted by an adjustment with lots)
    /// </summary>
    public static async Task CheckItems(StockService stock, IReadOnlyList<Guid> products, string document)
    {
        var seen = new HashSet<Guid>();
        for (var i = 0; i < products.Count; i++)
        {
            var field = $"items[{i}].productId";
            var product = await stock.Product(products[i]) ?? throw Problem.Invalid(field, "Produto não encontrado.").ToException();
            if (!product.ControlsStock)
            {
                throw Problem.Invalid(field, product.Sku + " não controla estoque.").ToException();
            }
            if (document == "contagem" && product.Tracked)
            {
                throw Problem.Invalid(field, product.Sku + " é rastreado por lote ou série: ajuste o estoque dele informando os lotes.").ToException();
            }
            if (!seen.Add(products[i]))
            {
                throw Problem.Invalid(field, "Produto repetido na " + document + ".").ToException();
            }
        }
    }

    public override Task BeforeDelete(CrudContext context, StockTransfer record)
    {
        DocumentNumbers.RequireEditable(record.Status, "draft");
        return Task.CompletedTask;
    }
}
