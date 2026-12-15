using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Documents;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Purchases;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.PurchaseReceipts;

public sealed class ListPurchaseReceipts : ListEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class ExportPurchaseReceipts : ExportEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class CountPurchaseReceipts : CountEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class PurchaseReceiptTrash : TrashEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class GetPurchaseReceipt : GetEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class CreatePurchaseReceipt : CreateEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class PutPurchaseReceipt : PutEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class DeletePurchaseReceipt : DeleteEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class PurchaseReceiptRevisions : RevisionsEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;
public sealed class RestorePurchaseReceipt : RestoreEndpoint<PurchaseReceiptResource, PurchaseReceipt, PurchaseReceiptRequest, PurchaseReceiptResponse>;

/// <summary>POST /v1/purchase-receipts/{id}/confirm: the stock in, the costs, the order and the payable</summary>
public sealed class ConfirmPurchaseReceipt : EndpointWithoutRequest<PurchaseReceiptResponse>
{
    private static readonly PurchaseReceiptResource Resource = new();

    public override void Configure()
    {
        Post("/v1/purchase-receipts/{recordId}/confirm");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "purchase_receipt",
        "purchase_receipts.confirm", (context, receipt) => context.Services.GetRequiredService<PurchaseFlows>().Confirm(receipt), ct), ct);
}

/// <summary>POST /v1/purchase-receipts/{id}/cancel: a confirmed one takes its goods back out and cancels its payable</summary>
public sealed class CancelPurchaseReceipt : EndpointWithoutRequest<PurchaseReceiptResponse>
{
    private static readonly PurchaseReceiptResource Resource = new();

    public override void Configure()
    {
        Post("/v1/purchase-receipts/{recordId}/cancel");
    }

    public override async Task HandleAsync(CancellationToken ct) => await Send.OkAsync(await this.Act(Resource, "purchase_receipt",
        "purchase_receipts.confirm", (context, receipt) => context.Services.GetRequiredService<PurchaseFlows>().Cancel(receipt), ct), ct);
}
