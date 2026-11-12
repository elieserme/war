using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Purchases;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.PurchaseOrders;

public sealed class ListPurchaseOrders : ListEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
public sealed class CountPurchaseOrders : CountEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
public sealed class PurchaseOrderTrash : TrashEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
public sealed class GetPurchaseOrder : GetEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
public sealed class CreatePurchaseOrder : CreateEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
public sealed class PutPurchaseOrder : PutEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
public sealed class DeletePurchaseOrder : DeleteEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
public sealed class PurchaseOrderRevisions : RevisionsEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
public sealed class RestorePurchaseOrder : RestoreEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;

/// <summary>POST /v1/purchase-orders/{id}/send: draft → sent</summary>
public sealed class SendPurchaseOrder : EndpointWithoutRequest<PurchaseOrderResponse>
{
    private static readonly PurchaseOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/purchase-orders/{recordId}/send");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "purchase_order",
        "purchase_orders.approve", (_, order) =>
        {
            if (order.Status != "draft")
            {
                throw DocumentNumbers.InvalidStatus(order.Status, "enviar");
            }
            order.Status = "sent";
            order.SentAt = Clock.Now();
            return Task.CompletedTask;
        }, ct), ct);
}

/// <summary>POST /v1/purchase-orders/{id}/cancel: only without confirmed receipts</summary>
public sealed class CancelPurchaseOrder : Endpoint<CancelOrderRequest, PurchaseOrderResponse>
{
    private static readonly PurchaseOrderResource Resource = new();

    public override void Configure()
    {
        Post("/v1/purchase-orders/{recordId}/cancel");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancelOrderRequest request, CancellationToken ct) => await Send.OkAsync(await this.Act(Resource,
        "purchase_order", "purchase_orders.approve", (_, order) =>
        {
            if (order.Status is not ("draft" or "sent"))
            {
                throw DocumentNumbers.InvalidStatus(order.Status, "cancelar");
            }
            order.Status = "cancelled";
            order.CancelledAt = Clock.Now();
            order.CancelReason = request.Reason!.Trim();
            return Task.CompletedTask;
        }, ct), ct);
}

/// <summary>POST /v1/purchase-orders/{id}/receive: a draft receipt of what is still to be received (201)</summary>
public sealed class ReceivePurchaseOrder(AppDbContext db, Writes writes, PurchaseFlows flows)
    : Endpoint<RecordPath, PurchaseReceipts.PurchaseReceiptResponse>
{
    private static readonly PurchaseOrderResource Resource = new();
    private static readonly PurchaseReceipts.PurchaseReceiptResource Receipts = new();

    public override void Configure()
    {
        Post("/v1/purchase-orders/{recordId}/receive");
        AllowAnonymous();
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var id = Ids.FromPath(path.RecordId);
        var caller = await this.Caller("purchase_receipts.create");
        Guid receipt;
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            await Locks.Row(db, "purchase_order", id, ct);
            var order = await Resource.Query(db).AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct)
                ?? throw Problem.NotFound().ToException();
            receipt = (await flows.Receive(order)).Id;
            await write.Commit(ct);
        }
        var answer = await Receipts.Query(db).AsNoTracking().FirstAsync(r => r.Id == receipt, ct);
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + "/v1/purchase-receipts/" + receipt;
        await Send.ResponseAsync(Receipts.Present(answer, caller), 201, ct);
    }
}
