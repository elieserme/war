namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalDocumentsEndpoints
{
    public static void MapFiscalDocumentEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/v1/sales-orders/{id:guid}/nfe", EmitNfeAsync)
            .WithTags("Fiscal")
            .Produces<System.Text.Json.Nodes.JsonObject>(StatusCodes.Status202Accepted)
            .WithSummary("Emit NF-e (model 55) for a sales order via local Unimake.DFe worker");

        routes.MapPost("/v1/sales-orders/{id:guid}/nfce", EmitNfceAsync)
            .WithTags("Fiscal")
            .Produces<System.Text.Json.Nodes.JsonObject>(StatusCodes.Status202Accepted)
            .WithSummary("Emit NFC-e (model 65) for a sales order via local Unimake.DFe worker");

        routes.MapPost("/v1/service-orders/{id:guid}/nfse", EmitNfseAsync)
            .WithTags("Fiscal")
            .Produces<System.Text.Json.Nodes.JsonObject>(StatusCodes.Status202Accepted)
            .WithSummary("Emit NFS-e for a service order locally via OpenAC.Net.NFSe");
    }
}
