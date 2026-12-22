using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Platform;
using FastEndpoints;

namespace Decisao.Api.Features.Fiscal;

// /v1/fiscal: fiscal.read sees the settings and the documents, fiscal.issue issues and sends them,
// fiscal.manage changes the settings, sends the certificate and cancels

internal static class FiscalRoutes
{
    public const string Read = "fiscal.read";
    public const string Manage = "fiscal.manage";
    public const string Issue = "fiscal.issue";

    /// <summary>pdf or xml, the last segment of the path</summary>
    public static string Kind(HttpContext context) => context.Request.Path.Value!.EndsWith("/xml", StringComparison.Ordinal) ? "xml" : "pdf";

    /// <summary>The file and the fields of a certificate upload</summary>
    public static async Task<Upload> Certificate(HttpContext context, CancellationToken ct)
    {
        try
        {
            return await Upload.Read(context.Request, ct);
        }
        catch (ProblemException e) when (e.Problem.Errors?.ContainsKey("file") == true)
        {
            throw Problem.Invalid("file", "Envie o certificado A1 (.pfx ou .p12) no campo file.").ToException();
        }
    }
}

public sealed class GetFiscalSettings(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/fiscal/settings");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(FiscalRoutes.Read);
        await Send.OkAsync(await fiscal.Settings(caller.CompanyId, ct), ct);
    }
}

public sealed class PutFiscalSettings(FiscalService fiscal) : Endpoint<FiscalSettingsInput, JsonNode>
{
    public override void Configure() => Put("/v1/fiscal/settings");

    public override async Task HandleAsync(FiscalSettingsInput r, CancellationToken ct)
    {
        var caller = await this.Caller(FiscalRoutes.Manage);
        await Send.OkAsync(await fiscal.PutSettings(caller.CompanyId, caller.UserId, r, ct), ct);
    }
}

/// <summary>PUT /v1/fiscal/certificate: multipart with file (the A1, .pfx or .p12) and password</summary>
public sealed class PutFiscalCertificate(FiscalService fiscal, Authenticator authenticator) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Put("/v1/fiscal/certificate");

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Caller();
        var upload = await FiscalRoutes.Certificate(HttpContext, ct);
        var caller = await this.Caller(FiscalRoutes.Manage);
        await Send.OkAsync(await fiscal.PutCertificate(caller.CompanyId, caller.UserId, upload.File, upload.Field("password"), ct), ct);
    }
}

public sealed class DeleteFiscalCertificate(FiscalService fiscal) : EndpointWithoutRequest
{
    public override void Configure() => Delete("/v1/fiscal/certificate");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(FiscalRoutes.Manage);
        await fiscal.DeleteCertificate(caller.CompanyId, caller.UserId, ct);
        await Send.NoContentAsync(ct);
    }
}

public sealed class PutFiscalPrefecture(FiscalService fiscal) : Endpoint<PrefectureInput, JsonNode>
{
    public override void Configure() => Put("/v1/fiscal/prefecture-credentials");

    public override async Task HandleAsync(PrefectureInput r, CancellationToken ct)
    {
        var caller = await this.Caller(FiscalRoutes.Manage);
        await Send.OkAsync(await fiscal.PutPrefecture(caller.CompanyId, caller.UserId, r, ct), ct);
    }
}

public sealed class GetFiscalCity(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/fiscal/cities/{ibge}");

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller(FiscalRoutes.Read);
        await Send.OkAsync(await fiscal.City(Route<string>("ibge", isRequired: false) ?? "", ct), ct);
    }
}

/// <summary>POST /v1/service-orders/{id}/nfse: 202 with the document</summary>
public sealed class IssueOrderNfse(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Post("/v1/service-orders/{recordId}/nfse");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        await Send.ResponseAsync(await fiscal.IssueNfse(caller.CompanyId, caller.UserId, id, ct), 202, ct);
    }
}

/// <summary>
/// POST /v1/service-orders/{id}/nfe and /v1/sales-orders/{id}/nfe: 202 with the document; a
/// contingency in the body is 422 (it is of the NFC-e)
/// </summary>
public sealed class IssueNfe(FiscalService fiscal) : Endpoint<NfceIssueInput, JsonNode>
{
    public override void Configure() => Post("/v1/service-orders/{recordId}/nfe", "/v1/sales-orders/{recordId}/nfe");

    public override async Task HandleAsync(NfceIssueInput r, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        var source = HttpContext.Request.Path.StartsWithSegments("/v1/service-orders") ? "service_order" : "sales_order";
        await Send.ResponseAsync(await fiscal.IssueNfe(source, caller.CompanyId, caller.UserId, id, r, ct), 202, ct);
    }
}

/// <summary>POST /v1/sales-orders/{id}/nfce: 202 with the document; with contingency, the NFC-e a PDV issued off-line</summary>
public sealed class IssueNfce(FiscalService fiscal) : Endpoint<NfceIssueInput, JsonNode>
{
    public override void Configure() => Post("/v1/sales-orders/{recordId}/nfce");

    public override async Task HandleAsync(NfceIssueInput r, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        await Send.ResponseAsync(await fiscal.IssueNfce(caller.CompanyId, caller.UserId, id, r, ct), 202, ct);
    }
}

/// <summary>
/// PUT /v1/fiscal/nfce-stations/{id}: registers the PDV of the contingência off-line of the NFC-e
/// (201, with the first series free) or refreshes its name (200). fiscal.issue: who sells.
/// </summary>
public sealed class PutNfceStation(FiscalService fiscal) : Endpoint<NfceStationInput, JsonNode>
{
    public override void Configure() => Put("/v1/fiscal/nfce-stations/{recordId}");

    public override async Task HandleAsync(NfceStationInput r, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        var (view, created) = await fiscal.PutStation(caller.CompanyId, caller.UserId, id, r, ct);
        if (created)
        {
            HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + $"/v1/fiscal/nfce-stations/{id}";
            await Send.ResponseAsync(view, 201, ct);
            return;
        }
        await Send.OkAsync(view, ct);
    }
}

/// <summary>GET /v1/fiscal/nfce-stations: the PDVs of the contingência off-line, by series</summary>
public sealed class ListNfceStations(FiscalService fiscal) : EndpointWithoutRequest<List<JsonObject>>
{
    public override void Configure() => Get("/v1/fiscal/nfce-stations");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(FiscalRoutes.Read);
        await Send.OkAsync(await fiscal.Stations(caller.CompanyId, ct), ct);
    }
}

public sealed class GetNfceStation(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/fiscal/nfce-stations/{recordId}");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Read, Route<string>("recordId", isRequired: false));
        await Send.OkAsync(await fiscal.Station(caller.CompanyId, id, ct), ct);
    }
}

/// <summary>
/// POST /v1/fiscal/nfce-stations/{id}/discards: a number of the PDV's series, used off-line for a
/// sale it discarded, inutilized at once (201 with the event; 200 with the one already there)
/// </summary>
public sealed class DiscardNfceNumber(FiscalService fiscal) : Endpoint<NfceDiscardInput, JsonNode>
{
    public override void Configure() => Post("/v1/fiscal/nfce-stations/{recordId}/discards");

    public override async Task HandleAsync(NfceDiscardInput r, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        var (view, created) = await fiscal.DiscardNumber(caller.CompanyId, caller.UserId, id, r, ct);
        if (created)
        {
            HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + $"/v1/fiscal-events/{view["id"]}";
            await Send.ResponseAsync(view, 201, ct);
            return;
        }
        await Send.OkAsync(view, ct);
    }
}

public sealed class ListFiscalDocuments(FiscalService fiscal) : EndpointWithoutRequest<List<JsonObject>>
{
    public override void Configure() => Get("/v1/fiscal-documents");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(FiscalRoutes.Read);
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var (items, total) = await fiscal.Documents(caller.CompanyId, parameters, page, size, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(items, ct);
    }
}

public sealed class GetFiscalDocument(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/fiscal-documents/{recordId}");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Read, Route<string>("recordId", isRequired: false));
        await Send.OkAsync(await fiscal.FullView(await fiscal.Document(caller.CompanyId, id, ct), ct), ct);
    }
}

/// <summary>POST /v1/fiscal-documents/{id}/refresh: the ACBr API asked now</summary>
public sealed class RefreshFiscalDocument(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Post("/v1/fiscal-documents/{recordId}/refresh");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        await fiscal.Document(caller.CompanyId, id, ct);
        fiscal.Acbr.Require();
        await Send.OkAsync(FiscalService.View(await fiscal.Check(false, caller.CompanyId, id, caller.UserId, DateTime.UtcNow, ct)), ct);
    }
}

/// <summary>
/// POST /v1/fiscal-documents/{id}/cancel: an authorized nota, with the reason (15 to 255
/// characters) and the code where the prefecture asks one
/// </summary>
public sealed class CancelFiscalDocument(FiscalService fiscal) : Endpoint<CancelInput, JsonNode>
{
    public override void Configure() => Post("/v1/fiscal-documents/{recordId}/cancel");

    public override async Task HandleAsync(CancelInput r, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Manage, Route<string>("recordId", isRequired: false));
        // The document of another company is not found, whatever the body
        var d = await fiscal.Document(caller.CompanyId, id, ct);
        var (reason, code) = FiscalService.CheckCancel(r);
        await Send.OkAsync(FiscalService.View(await fiscal.Cancel(d, reason, code, caller.UserId, ct)), ct);
    }
}

public sealed class EmailFiscalDocument(FiscalService fiscal) : Endpoint<EmailInput>
{
    public override void Configure() => Post("/v1/fiscal-documents/{recordId}/email");

    public override async Task HandleAsync(EmailInput r, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        await fiscal.Email(caller.CompanyId, id, r, ct);
        await Send.NoContentAsync(ct);
    }
}

public sealed class CorrectFiscalDocument(FiscalService fiscal) : Endpoint<CorrectionInput, JsonNode>
{
    public override void Configure() => Post("/v1/fiscal-documents/{recordId}/correction");

    public override async Task HandleAsync(CorrectionInput r, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        await Send.OkAsync(await fiscal.Correct(caller.CompanyId, caller.UserId, id, r, ct), ct);
    }
}

/// <summary>GET /v1/fiscal-documents/{id}/pdf and /xml: a link to the file in the storage</summary>
public sealed class GetFiscalDocumentFile(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/fiscal-documents/{recordId}/pdf", "/v1/fiscal-documents/{recordId}/xml");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Read, Route<string>("recordId", isRequired: false));
        await Send.OkAsync(await fiscal.File(await fiscal.Document(caller.CompanyId, id, ct), FiscalRoutes.Kind(HttpContext), ct), ct);
    }
}

public sealed class CreateInutilization(FiscalService fiscal) : Endpoint<InutilizationInput, JsonNode>
{
    public override void Configure() => Post("/v1/fiscal/inutilizations");

    public override async Task HandleAsync(InutilizationInput r, CancellationToken ct)
    {
        var caller = await this.Caller(FiscalRoutes.Manage);
        var view = await fiscal.Inutilize(caller.CompanyId, caller.UserId, r, ct);
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + $"/v1/fiscal-events/{view["id"]}";
        await Send.ResponseAsync(view, 201, ct);
    }
}

public sealed class ListInutilizations(FiscalService fiscal) : EndpointWithoutRequest<List<JsonObject>>
{
    public override void Configure() => Get("/v1/fiscal/inutilizations");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(FiscalRoutes.Read);
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var (items, total) = await fiscal.Inutilizations(caller.CompanyId, page, size, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(items, ct);
    }
}

/// <summary>POST /v1/fiscal-events/{id}/refresh: the ACBr API asked now</summary>
public sealed class RefreshFiscalEvent(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Post("/v1/fiscal-events/{recordId}/refresh");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Issue, Route<string>("recordId", isRequired: false));
        await fiscal.Event(caller.CompanyId, id, ct);
        fiscal.Acbr.Require();
        await Send.OkAsync(FiscalService.View(await fiscal.CheckEvent(caller.CompanyId, id, caller.UserId, DateTime.UtcNow, ct)), ct);
    }
}

public sealed class GetFiscalEventFile(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/fiscal-events/{recordId}/pdf", "/v1/fiscal-events/{recordId}/xml");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(FiscalRoutes.Read, Route<string>("recordId", isRequired: false));
        await Send.OkAsync(await fiscal.EventFile(caller.CompanyId, id, FiscalRoutes.Kind(HttpContext), ct), ct);
    }
}

// ---- the platform (operators), and the files of the NFS-e of an invoice for the company

public sealed class GetPlatformFiscalSettings(FiscalService fiscal, PlatformAuthenticator authenticator) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/platform/fiscal/settings");

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        await Send.OkAsync(await fiscal.PlatformSettings(ct), ct);
    }
}

public sealed class PutPlatformFiscalSettings(FiscalService fiscal, PlatformAuthenticator authenticator) : Endpoint<PlatformFiscalInput, JsonNode>
{
    public override void Configure() => Put("/v1/platform/fiscal/settings");

    public override async Task HandleAsync(PlatformFiscalInput r, CancellationToken ct) =>
        await Send.OkAsync(await fiscal.PutPlatformSettings(await authenticator.Operator(), r, ct), ct);
}

public sealed class PutPlatformFiscalCertificate(FiscalService fiscal, PlatformAuthenticator authenticator) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Put("/v1/platform/fiscal/certificate");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var upload = await FiscalRoutes.Certificate(HttpContext, ct);
        await Send.OkAsync(await fiscal.PutPlatformCertificate(caller, upload.File, upload.Field("password"), ct), ct);
    }
}

public sealed class DeletePlatformFiscalCertificate(FiscalService fiscal, PlatformAuthenticator authenticator) : EndpointWithoutRequest
{
    public override void Configure() => Delete("/v1/platform/fiscal/certificate");

    public override async Task HandleAsync(CancellationToken ct)
    {
        await fiscal.DeletePlatformCertificate(await authenticator.Operator(), ct);
        await Send.NoContentAsync(ct);
    }
}

public sealed class ListPlatformFiscalDocuments(FiscalService fiscal, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<JsonObject>>
{
    public override void Configure() => Get("/v1/platform/fiscal-documents");

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var (items, total) = await fiscal.PlatformDocuments(parameters, page, size, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(items, ct);
    }
}

public sealed class GetPlatformFiscalDocument(FiscalService fiscal, PlatformAuthenticator authenticator) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/platform/fiscal-documents/{recordId}");

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        await Send.OkAsync(FiscalService.View(await fiscal.PlatformDocument(Ids.FromPath(Route<string>("recordId", isRequired: false)), ct)), ct);
    }
}

public sealed class RefreshPlatformFiscalDocument(FiscalService fiscal, PlatformAuthenticator authenticator) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Post("/v1/platform/fiscal-documents/{recordId}/refresh");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var d = await fiscal.PlatformDocument(Ids.FromPath(Route<string>("recordId", isRequired: false)), ct);
        fiscal.Acbr.Require();
        await Send.OkAsync(FiscalService.View(await fiscal.Check(true, d.CompanyId, d.Id, caller.AccountId, DateTime.UtcNow, ct)), ct);
    }
}

public sealed class CancelPlatformFiscalDocument(FiscalService fiscal, PlatformAuthenticator authenticator) : Endpoint<CancelInput, JsonNode>
{
    public override void Configure() => Post("/v1/platform/fiscal-documents/{recordId}/cancel");

    public override async Task HandleAsync(CancelInput r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await fiscal.CancelPlatform(caller, Ids.FromPath(Route<string>("recordId", isRequired: false)), r, ct), ct);
    }
}

public sealed class GetPlatformFiscalDocumentFile(FiscalService fiscal, PlatformAuthenticator authenticator) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/platform/fiscal-documents/{recordId}/pdf", "/v1/platform/fiscal-documents/{recordId}/xml");

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var d = await fiscal.PlatformDocument(Ids.FromPath(Route<string>("recordId", isRequired: false)), ct);
        await Send.OkAsync(await fiscal.File(d, FiscalRoutes.Kind(HttpContext), ct), ct);
    }
}

/// <summary>POST /v1/platform/invoices/{id}/nfse: 202 with the document</summary>
public sealed class IssueInvoiceNfse(FiscalService fiscal, PlatformAuthenticator authenticator) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Post("/v1/platform/invoices/{recordId}/nfse");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.ResponseAsync(await fiscal.IssueInvoiceNfse(caller, Ids.FromPath(Route<string>("recordId", isRequired: false)), ct), 202, ct);
    }
}

/// <summary>GET /v1/billing/invoices/{id}/nfse/pdf (and /xml), for who manages the subscription</summary>
public sealed class GetInvoiceNfseFile(FiscalService fiscal) : EndpointWithoutRequest<JsonNode>
{
    public override void Configure() => Get("/v1/billing/invoices/{recordId}/nfse/pdf", "/v1/billing/invoices/{recordId}/nfse/xml");

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId("billing.manage", Route<string>("recordId", isRequired: false));
        await Send.OkAsync(await fiscal.InvoiceFile(caller.CompanyId, id, FiscalRoutes.Kind(HttpContext), ct), ct);
    }
}
