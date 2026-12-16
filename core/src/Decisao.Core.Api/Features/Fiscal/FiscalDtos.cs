using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record FiscalSettingsResponse(
    [property: JsonPropertyName("nfeEnabled")] bool NfeEnabled,
    [property: JsonPropertyName("nfeEnvironment")] string NfeEnvironment,
    [property: JsonPropertyName("nfeSeries")] short NfeSeries,
    [property: JsonPropertyName("nfeNextNumberHomologacao")] int NfeNextNumberHomologacao,
    [property: JsonPropertyName("nfeNextNumberProducao")] int NfeNextNumberProducao,
    [property: JsonPropertyName("nfeOperationNature")] string NfeOperationNature,
    [property: JsonPropertyName("nfeCfopInternal")] string NfeCfopInternal,
    [property: JsonPropertyName("nfeCfopInterstate")] string NfeCfopInterstate,
    [property: JsonPropertyName("nfeAdditionalInfo")] string? NfeAdditionalInfo,
    [property: JsonPropertyName("nfceEnabled")] bool NfceEnabled,
    [property: JsonPropertyName("nfceEnvironment")] string NfceEnvironment,
    [property: JsonPropertyName("nfceSeries")] short NfceSeries,
    [property: JsonPropertyName("nfceNextNumberHomologacao")] int NfceNextNumberHomologacao,
    [property: JsonPropertyName("nfceNextNumberProducao")] int NfceNextNumberProducao,
    [property: JsonPropertyName("nfceCscId")] int? NfceCscId,
    [property: JsonPropertyName("nfceHasCsc")] bool NfceHasCsc,
    [property: JsonPropertyName("nfseEnabled")] bool NfseEnabled,
    [property: JsonPropertyName("nfseEnvironment")] string NfseEnvironment,
    [property: JsonPropertyName("nfseProvider")] string? NfseProvider,
    [property: JsonPropertyName("nfseNationalCode")] string? NfseNationalCode,
    [property: JsonPropertyName("nfseMunicipalCode")] string? NfseMunicipalCode,
    [property: JsonPropertyName("nfseIssRate")] decimal? NfseIssRate,
    [property: JsonPropertyName("nfseSpecialRegime")] short NfseSpecialRegime,
    [property: JsonPropertyName("certificate")] FiscalCertificateSummary? Certificate);

public sealed record FiscalCertificateSummary(
    [property: JsonPropertyName("subject")] string? Subject,
    [property: JsonPropertyName("cnpj")] string? Cnpj,
    [property: JsonPropertyName("issuer")] string? Issuer,
    [property: JsonPropertyName("serial")] string? Serial,
    [property: JsonPropertyName("thumbprint")] string? Thumbprint,
    [property: JsonPropertyName("validFrom")] string? ValidFrom,
    [property: JsonPropertyName("validUntil")] string? ValidUntil,
    [property: JsonPropertyName("uploadedAt")] string? UploadedAt);

public sealed record UpdateFiscalSettingsRequest(
    bool NfeEnabled,
    string NfeEnvironment,
    [property: Range(1, 999)] short NfeSeries,
    [property: Range(1, 999999999)] int NfeNextNumberHomologacao,
    [property: Range(1, 999999999)] int NfeNextNumberProducao,
    [property: Required, StringLength(60)] string NfeOperationNature,
    [property: Required, StringLength(4)] string NfeCfopInternal,
    [property: Required, StringLength(4)] string NfeCfopInterstate,
    [property: StringLength(2000)] string? NfeAdditionalInfo,
    bool NfceEnabled,
    string NfceEnvironment,
    [property: Range(1, 999)] short NfceSeries,
    [property: Range(1, 999999999)] int NfceNextNumberHomologacao,
    [property: Range(1, 999999999)] int NfceNextNumberProducao,
    int? NfceCscId,
    string? NfceCsc,
    bool NfseEnabled,
    string NfseEnvironment,
    string? NfseNationalCode,
    string? NfseMunicipalCode,
    decimal? NfseIssRate,
    short NfseSpecialRegime);

public sealed record UploadCertificateRequest(
    [property: Required] string PfxBase64,
    [property: Required] string Password);

public sealed record FiscalCityCapabilityResponse(
    [property: JsonPropertyName("ibgeCode")] string IbgeCode,
    [property: JsonPropertyName("city")] string? City,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("supported")] bool Supported,
    [property: JsonPropertyName("provider")] string? Provider,
    [property: JsonPropertyName("nationalPatternSupported")] bool NationalPatternSupported);

public sealed record FiscalEngineStatusResponse(
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("nfseEngine")] string NfseEngine,
    [property: JsonPropertyName("nfseMunicipalitiesLoaded")] int NfseMunicipalitiesLoaded,
    [property: JsonPropertyName("nfeWorkerReachable")] bool NfeWorkerReachable,
    [property: JsonPropertyName("nfeEngine")] string NfeEngine);

// ---- IPC contracts between Core.Api (AOT) and Core.FiscalWorker (JIT / Unimake.DFe)

public sealed record WorkerHealthResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("engine")] string Engine);

public sealed record WorkerSefazStatusRequest(
    [property: JsonPropertyName("ufCode")] int UfCode,
    [property: JsonPropertyName("model")] int Model,
    [property: JsonPropertyName("production")] bool Production,
    [property: JsonPropertyName("pfxBase64")] string PfxBase64,
    [property: JsonPropertyName("password")] string Password);

public sealed record WorkerSefazStatusResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("statusCode")] int StatusCode,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("rawXml")] string? RawXml);

public sealed record DanfsePreviewRequest(
    [property: Required] string Number,
    [property: Required] string ProviderName,
    [property: Required] string ProviderCnpj,
    [property: Required] string CustomerName,
    [property: Required] string ServiceDescription,
    decimal Amount);

public sealed record SealedCertificatePayload(
    [property: JsonPropertyName("pfxBase64")] string PfxBase64,
    [property: JsonPropertyName("password")] string Password);

// ---- Additional IPC contracts for Decisao.Core.FiscalWorker (Unimake.DFe)

public sealed record WorkerEmitNfeRequest(
    [property: JsonPropertyName("ufCode")] int UfCode,
    [property: JsonPropertyName("model")] int Model,
    [property: JsonPropertyName("production")] bool Production,
    [property: JsonPropertyName("pfxBase64")] string PfxBase64,
    [property: JsonPropertyName("password")] string Password,
    [property: JsonPropertyName("nfeXml")] string NfeXml,
    [property: JsonPropertyName("cscId")] string? CscId = null,
    [property: JsonPropertyName("cscToken")] string? CscToken = null);

public sealed record WorkerEmitNfeResponse(
    [property: JsonPropertyName("authorized")] bool Authorized,
    [property: JsonPropertyName("statusCode")] int StatusCode,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("accessKey")] string? AccessKey,
    [property: JsonPropertyName("protocol")] string? Protocol,
    [property: JsonPropertyName("authorizedXml")] string? AuthorizedXml,
    [property: JsonPropertyName("rawReturnXml")] string? RawReturnXml);

public sealed record WorkerCancelNfeRequest(
    [property: JsonPropertyName("ufCode")] int UfCode,
    [property: JsonPropertyName("model")] int Model,
    [property: JsonPropertyName("production")] bool Production,
    [property: JsonPropertyName("pfxBase64")] string PfxBase64,
    [property: JsonPropertyName("password")] string Password,
    [property: JsonPropertyName("emitterCnpj")] string EmitterCnpj,
    [property: JsonPropertyName("accessKey")] string AccessKey,
    [property: JsonPropertyName("protocol")] string Protocol,
    [property: JsonPropertyName("justification")] string Justification);

public sealed record WorkerCceNfeRequest(
    [property: JsonPropertyName("ufCode")] int UfCode,
    [property: JsonPropertyName("production")] bool Production,
    [property: JsonPropertyName("pfxBase64")] string PfxBase64,
    [property: JsonPropertyName("password")] string Password,
    [property: JsonPropertyName("emitterCnpj")] string EmitterCnpj,
    [property: JsonPropertyName("accessKey")] string AccessKey,
    [property: JsonPropertyName("sequenceNumber")] int SequenceNumber,
    [property: JsonPropertyName("correctionText")] string CorrectionText);

public sealed record WorkerInutilizarNfeRequest(
    [property: JsonPropertyName("ufCode")] int UfCode,
    [property: JsonPropertyName("model")] int Model,
    [property: JsonPropertyName("production")] bool Production,
    [property: JsonPropertyName("pfxBase64")] string PfxBase64,
    [property: JsonPropertyName("password")] string Password,
    [property: JsonPropertyName("emitterCnpj")] string EmitterCnpj,
    [property: JsonPropertyName("yearTwoDigits")] int YearTwoDigits,
    [property: JsonPropertyName("series")] int Series,
    [property: JsonPropertyName("numberStart")] int NumberStart,
    [property: JsonPropertyName("numberEnd")] int NumberEnd,
    [property: JsonPropertyName("justification")] string Justification);

public sealed record WorkerFiscalEventResponse(
    [property: JsonPropertyName("approved")] bool Approved,
    [property: JsonPropertyName("statusCode")] int StatusCode,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("protocol")] string? Protocol,
    [property: JsonPropertyName("rawReturnXml")] string? RawReturnXml);

// ---- Fiscal Document & Event API DTOs

public sealed record EmitFiscalRequest(
    string? Environment = null,
    string? Notes = null,
    string? ServiceDescription = null,
    string? ServiceCode = null,
    decimal? IssRate = null);

public sealed record CancelFiscalDocumentRequest(
    [property: Required, StringLength(255, MinimumLength = 15)] string Reason);

public sealed record CartaCorrecaoRequest(
    [property: Required, StringLength(1000, MinimumLength = 15)] string Correction);

public sealed record InutilizarNumeracaoRequest(
    short Model,
    [property: Range(1, 999)] short Series,
    [property: Range(1, 999999999)] int NumberStart,
    [property: Range(1, 999999999)] int NumberEnd,
    short? Year,
    [property: Required, StringLength(255, MinimumLength = 15)] string Reason);

public sealed record FiscalMessageItem(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message);

public sealed record FiscalDocumentResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("environment")] string Environment,
    [property: JsonPropertyName("sourceType")] string SourceType,
    [property: JsonPropertyName("sourceId")] string SourceId,
    [property: JsonPropertyName("sourceCode")] string SourceCode,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("series")] string? Series,
    [property: JsonPropertyName("number")] string? Number,
    [property: JsonPropertyName("accessKey")] string? AccessKey,
    [property: JsonPropertyName("verificationCode")] string? VerificationCode,
    [property: JsonPropertyName("linkUrl")] string? LinkUrl,
    [property: JsonPropertyName("customerName")] string? CustomerName,
    [property: JsonPropertyName("amount")] decimal Amount,
    [property: JsonPropertyName("messages")] FiscalMessageItem[] Messages,
    [property: JsonPropertyName("hasXml")] bool HasXml,
    [property: JsonPropertyName("hasPdf")] bool HasPdf,
    [property: JsonPropertyName("issuedAt")] string? IssuedAt,
    [property: JsonPropertyName("authorizedAt")] string? AuthorizedAt,
    [property: JsonPropertyName("cancelReason")] string? CancelReason,
    [property: JsonPropertyName("cancelledAt")] string? CancelledAt,
    [property: JsonPropertyName("createdAt")] string? CreatedAt);

public sealed record FiscalEventResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("environment")] string Environment,
    [property: JsonPropertyName("documentId")] string? DocumentId,
    [property: JsonPropertyName("sequence")] short? Sequence,
    [property: JsonPropertyName("model")] short Model,
    [property: JsonPropertyName("series")] short? Series,
    [property: JsonPropertyName("numberStart")] int? NumberStart,
    [property: JsonPropertyName("numberEnd")] int? NumberEnd,
    [property: JsonPropertyName("year")] short? Year,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("protocol")] string? Protocol,
    [property: JsonPropertyName("messages")] FiscalMessageItem[] Messages,
    [property: JsonPropertyName("createdAt")] string CreatedAt);
