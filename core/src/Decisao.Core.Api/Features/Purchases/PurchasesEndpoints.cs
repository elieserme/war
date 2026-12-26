using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    public static void MapPurchasesEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/v1/purchase-orders/{id:guid}/send", SendOrderAsync)
            .WithTags("PurchaseOrders")
            .Produces<JsonObject>()
            .WithSummary("Mark draft purchase order as sent");

        routes.MapPost("/v1/purchase-orders/{id:guid}/cancel", CancelOrderAsync)
            .WithTags("PurchaseOrders")
            .Produces<JsonObject>()
            .WithSummary("Cancel a draft or sent purchase order");

        routes.MapPost("/v1/purchase-orders/{id:guid}/receive", CreateReceiptFromOrderAsync)
            .WithTags("PurchaseOrders")
            .Produces<JsonObject>(StatusCodes.Status201Created)
            .WithSummary("Create a draft purchase receipt from remaining items of an order");

        routes.MapCrudResource("/v1/purchase-orders", OrderSpec, "PurchaseOrders");

        routes.MapPost("/v1/purchase-receipts/{id:guid}/return-item", ReceiptReturns.PostAsync)
            .WithTags("PurchaseReceipts")
            .Produces<JsonObject>()
            .WithSummary("Return part of a manual purchase receipt and credit the supplier balance");

        routes.MapPost("/v1/purchase-receipts/{id:guid}/confirm", ConfirmReceiptAsync)
            .WithTags("PurchaseReceipts")
            .Produces<JsonObject>()
            .WithSummary("Confirm receipt: move stock in, update costs, update order, and generate payable");

        routes.MapPost("/v1/purchase-receipts/{id:guid}/cancel", CancelReceiptAsync)
            .WithTags("PurchaseReceipts")
            .Produces<JsonObject>()
            .WithSummary("Cancel receipt and reverse stock & unpaid payable if confirmed");

        routes.MapCrudResource("/v1/purchase-receipts", ReceiptSpec, "PurchaseReceipts");
    }
}
