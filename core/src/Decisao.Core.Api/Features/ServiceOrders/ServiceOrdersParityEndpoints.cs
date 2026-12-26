namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    public static void MapServiceOrdersParityEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/service-orders/{id:guid}/attachments", ListAttachmentsAsync)
            .WithTags("ServiceOrders")
            .WithSummary("List attachments of a service order");

        routes.MapPost("/v1/service-orders/{id:guid}/attachments", UploadAttachmentAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Upload photo (PNG/JPEG/WebP) or PDF attachment to a service order");

        routes.MapDelete("/v1/service-orders/{id:guid}/attachments/{attachmentId:guid}", DeleteAttachmentAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Delete an attachment from a service order");

        routes.MapPut("/v1/service-orders/{id:guid}/equipments", ReplaceEquipmentsAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Replace equipments list of an editable service order");

        routes.MapPut("/v1/service-orders/{id:guid}/items", ReplaceItemsAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Replace parts and services items of an editable service order and refresh reservations");

        routes.MapPost("/v1/service-orders/{id:guid}/nfe", EmitServiceOrderPartsNfeAsync)
            .WithTags("Fiscal")
            .Produces<System.Text.Json.Nodes.JsonObject>(StatusCodes.Status202Accepted)
            .WithSummary("Emit NF-e (model 55) for the parts (products) of a service order via FiscalWorkerClient");

        routes.MapGet("/v1/service-orders/{id:guid}/print", PrintServiceOrderPdfAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Get data for printing the service order entry/delivery sheet");

        routes.MapPut("/v1/service-orders/{id:guid}/signature", SaveSignatureAsync)
            .WithTags("ServiceOrders")
            .WithSummary("Save customer or technician signature image on a service order (multipart or JSON base64)");
    }
}
