namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private const short ModelNfe = 55;
    private const short ModelNfce = 65;

    public static void MapFiscalParityEndpoints(this IEndpointRouteBuilder routes)
    {
        var docs = routes.MapGroup("/v1/fiscal-documents").WithTags("Fiscal");

        docs.MapGet("", ListDocumentsAsync)
            .WithSummary("List fiscal documents (NF-e, NFC-e, NFS-e) with filtering and pagination");

        docs.MapGet("/{id:guid}", GetDocumentAsync)
            .WithSummary("Get fiscal document details including NF-e corrections");

        docs.MapPost("/{id:guid}/cancel", CancelDocumentAsync)
            .WithSummary("Cancel an authorized fiscal document via local Unimake.DFe worker or OpenAC.Net.NFSe");

        docs.MapPost("/{id:guid}/correction", CorrectDocumentAsync)
            .WithSummary("Issue a Carta de Correção Eletrônica (CC-e) for an authorized NF-e");

        docs.MapPost("/{id:guid}/email", EmailDocumentAsync)
            .WithSummary("Send an authorized fiscal document by e-mail via IMailer / email_outbox");

        docs.MapGet("/{id:guid}/pdf", GetDocumentPdfUrlAsync)
            .WithSummary("Get presigned URL for fiscal document PDF (rendering locally when needed)");

        docs.MapGet("/{id:guid}/xml", GetDocumentXmlUrlAsync)
            .WithSummary("Get presigned URL for fiscal document XML");

        docs.MapPost("/{id:guid}/refresh", RefreshDocumentAsync)
            .WithSummary("Refresh a pending or cancelling fiscal document status locally");

        var fiscal = routes.MapGroup("/v1/fiscal").WithTags("Fiscal");

        fiscal.MapGet("/inutilizations", ListInutilizationsAsync)
            .WithSummary("List NF-e / NFC-e numbering inutilizations");

        fiscal.MapPost("/inutilizations", CreateInutilizationAsync)
            .WithSummary("Inutilize unused NF-e / NFC-e numbering range via local Unimake.DFe worker");

        fiscal.MapGet("/nfce-stations", ListNfceStationsAsync)
            .WithSummary("List NFC-e offline contingency PDV stations");

        fiscal.MapGet("/nfce-stations/{id:guid}", GetNfceStationAsync)
            .WithSummary("Get NFC-e offline contingency PDV station details");

        fiscal.MapPut("/nfce-stations/{id:guid}", PutNfceStationAsync)
            .WithSummary("Register or update an NFC-e offline contingency PDV station");

        fiscal.MapPost("/nfce-stations/{id:guid}/discards", DiscardNfceNumberAsync)
            .WithSummary("Inutilize a discarded offline NFC-e number from a PDV station");

        fiscal.MapPut("/prefecture-credentials", PutPrefectureCredentialsAsync)
            .WithSummary("Store or clear sealed municipal prefecture credentials for NFS-e");

        var events = routes.MapGroup("/v1/fiscal-events").WithTags("Fiscal");

        events.MapGet("/{id:guid}/pdf", GetEventPdfUrlAsync)
            .WithSummary("Get presigned URL for registered fiscal event PDF (CC-e or Inutilização)");

        events.MapGet("/{id:guid}/xml", GetEventXmlUrlAsync)
            .WithSummary("Get presigned URL for registered fiscal event XML");

        events.MapPost("/{id:guid}/refresh", RefreshEventAsync)
            .WithSummary("Refresh a pending fiscal event status locally");
    }
}
