using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.StockTransfers;

public sealed class ListStockTransfers : ListEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class ExportStockTransfers : ExportEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class CountStockTransfers : CountEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class StockTransferTrash : TrashEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class GetStockTransfer : GetEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class CreateStockTransfer : CreateEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class PutStockTransfer : PutEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class DeleteStockTransfer : DeleteEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class StockTransferRevisions : RevisionsEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;
public sealed class RestoreStockTransfer : RestoreEndpoint<StockTransferResource, StockTransfer, StockTransferRequest, StockTransferResponse>;

/// <summary>POST /v1/stock/transfers/{id}/complete: out of the origin at its average cost, into the destination with that cost</summary>
public sealed class CompleteStockTransfer : FastEndpoints.EndpointWithoutRequest<StockTransferResponse>
{
    private static readonly StockTransferResource Resource = new();

    public override void Configure()
    {
        Post("/v1/stock/transfers/{recordId}/complete");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "stock_transfer",
        "stock.transfer", async (context, transfer) =>
        {
            if (transfer.Status != "draft")
            {
                throw Common.Documents.DocumentNumbers.InvalidStatus(transfer.Status, "concluir");
            }
            var stock = context.Services.GetRequiredService<Stock.StockService>();
            await stock.RequireWarehouse(transfer.FromWarehouseId, "fromWarehouseId");
            await stock.RequireWarehouse(transfer.ToWarehouseId, "toWarehouseId");
            var lines = transfer.Items.Select(i => new Stock.StockLine(i.ProductId, i.Quantity, null, null, Stock.Lots.Stored(i.Lots))).ToList();
            await stock.LockTransfer(transfer.FromWarehouseId, transfer.ToWarehouseId, lines.Select(l => l.Product));
            var outs = await stock.MoveLines(transfer.FromWarehouseId, Stock.StockService.Out,
                Stock.StockSource.Of("transfer_out", "stock_transfer", transfer.Id), lines, false);
            // The destination gets the cost the origin had
            var ins = lines.Select((line, i) => outs[i] is { } moved ? line with { UnitCost = moved.UnitCost } : line).ToList();
            await stock.MoveLines(transfer.ToWarehouseId, Stock.StockService.In,
                Stock.StockSource.Of("transfer_in", "stock_transfer", transfer.Id), ins, false);
            transfer.Status = "completed";
            transfer.CompletedAt = Common.Clock.Now();
        }, ct), ct);
}

/// <summary>POST /v1/stock/transfers/{id}/cancel: draft → cancelled</summary>
public sealed class CancelStockTransfer : FastEndpoints.EndpointWithoutRequest<StockTransferResponse>
{
    private static readonly StockTransferResource Resource = new();

    public override void Configure()
    {
        Post("/v1/stock/transfers/{recordId}/cancel");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "stock_transfer",
        "stock.transfer", (_, transfer) =>
        {
            if (transfer.Status != "draft")
            {
                throw Common.Documents.DocumentNumbers.InvalidStatus(transfer.Status, "cancelar");
            }
            transfer.Status = "cancelled";
            return Task.CompletedTask;
        }, ct), ct);
}
