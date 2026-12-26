using System.Text.Json.Nodes;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesParityEndpoints
{
    public static void MapPurchasesParityEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/purchase-orders/{id:guid}/print", PrintPurchaseOrderPdfAsync)
            .WithTags("PurchaseOrders")
            .Produces<JsonObject>()
            .WithSummary("Get data for printing the purchase order");

        routes.MapPost("/v1/purchase-receipts/parse-nfe-xml", ParseNfeXmlAsync)
            .WithTags("PurchaseReceipts")
            .Produces<NfeImportPreviewResponse>()
            .WithSummary("Parse NF-e XML via System.Xml.Linq.XDocument and match supplier/products");

        routes.MapPost("/v1/purchase-receipts/import-nfe", ImportNfeAsync)
            .WithTags("PurchaseReceipts")
            .Produces<JsonObject>(StatusCodes.Status201Created)
            .Produces<JsonObject>()
            .WithSummary("Import parsed NF-e XML into a draft purchase receipt");

        routes.MapPost("/v1/purchase-receipts/nfe-by-key", NfeByKeyAsync)
            .WithTags("PurchaseReceipts")
            .Produces<NfeKeyLookupResponse>(StatusCodes.Status200OK)
            .Produces<NfeImportPreviewResponse>()
            .WithSummary("Validate 44-digit NF-e access key, check duplicate receipts, and load stored XML if available");
    }
}
