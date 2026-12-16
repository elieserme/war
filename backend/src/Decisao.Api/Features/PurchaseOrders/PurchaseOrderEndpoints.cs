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
public sealed class ExportPurchaseOrders : ExportEndpoint<PurchaseOrderResource, PurchaseOrder, PurchaseOrderRequest, PurchaseOrderResponse>;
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
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var id = Ids.FromPath(path.RecordId);
        var caller = await this.Caller("purchase_receipts.create");
        Guid receipt;
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            await Locks.Row(db, "purchase_order", id, ct);
            var order = (await Crud.Read(Resource, db.Sql, db.Sql.From<Domain.Entities.PurchaseOrder>($"t.id = {id}"), ct)).FirstOrDefault()
                ?? throw Problem.NotFound().ToException();
            receipt = (await flows.Receive(order)).Id;
            await write.Commit(ct);
        }
        var answer = await Crud.Stored(Receipts, db.Sql, receipt, ct);
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + "/v1/purchase-receipts/" + receipt;
        await Send.ResponseAsync(Receipts.Present(answer, caller), 201, ct);
    }
}

public sealed record PurchasePrint(Sales.Party? Company, Sales.StoreParty? Store, Sales.Party? Supplier, PurchaseOrderResponse Order,
    string? PaymentTerm, string TotalInWords);

/// <summary>
/// GET /v1/purchase-orders/{id}/print: the data of the printed purchase order (04 §11.5), which
/// the web prints and sends to the supplier
/// </summary>
public sealed class PrintPurchaseOrder(AppDbContext db) : Endpoint<RecordPath, PurchasePrint>
{
    private static readonly PurchaseOrderResource Resource = new();

    public override void Configure()
    {
        Get("/v1/purchase-orders/{recordId}/print");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId("purchase_orders.read", path.RecordId);
        var order = await Crud.Find(Resource, db.Sql, caller, id, ct) ?? throw Problem.NotFound().ToException();
        var term = order.PaymentTermId is { } termId
            ? await db.PaymentTerms.Where(t => t.Id == termId).Select(t => t.Name).FirstOrDefaultAsync(ct)
            : null;
        await Send.OkAsync(new PurchasePrint(await Sales.Printing.Company(db, caller.CompanyId), await Sales.Printing.Store(db, order.StoreId),
            await Sales.Printing.Partner(db, order.SupplierId), Resource.Present(order, caller), term, Sales.InWords.Of(order.Total)), ct);
    }
}
