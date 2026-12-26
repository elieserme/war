using System.Globalization;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalDocumentsEndpoints
{
    private static Task<IResult> EmitNfeAsync(
        HttpContext ctx,
        Guid id,
        EmitFiscalRequest? req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct) =>
        EmitSaleNfeInternalAsync(ctx, id, model: 55, req ?? new EmitFiscalRequest(), db, sealer, storage, worker, ct);

    private static Task<IResult> EmitNfceAsync(
        HttpContext ctx,
        Guid id,
        EmitFiscalRequest? req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct) =>
        EmitSaleNfeInternalAsync(ctx, id, model: 65, req ?? new EmitFiscalRequest(), db, sealer, storage, worker, ct);

    private static async Task<IResult> EmitSaleNfeInternalAsync(
        HttpContext ctx,
        Guid saleId,
        int model,
        EmitFiscalRequest req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        worker.RequireConfigured();

        // Commit the number before dispatch so the worker never waits on a database transaction.
        var prep = await PrepareSaleEmissionAsync(db, caller, saleId, model, req, sealer, ct);

        return await DispatchGoodsAsync(db, caller, prep, cert, storage, worker, ct);
    }

    internal static async Task<IResult> DispatchGoodsAsync(DbSession db, CallerContext caller,
        GoodsIssue prep, SealedCertificatePayload cert, IFileStorage storage, FiscalWorkerClient worker, CancellationToken ct)
    {
        var model = prep.BuildContext.Model;
        var kind = model == 65 ? "nfce" : "nfe";
        var enviXml = prep.Xml;
        var workerResp = await worker.EmitNfeAsync(new WorkerEmitNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(prep.BuildContext.EmitterState),
            Model: model,
            Production: prep.BuildContext.Production,
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            NfeXml: enviXml,
            CscId: prep.CscId,
            CscToken: prep.CscToken), ct);

        var docId = prep.Id;
        // Processing, duplicate and inconclusive responses need a protocol lookup, not a new issue.
        var mismatch = !string.IsNullOrWhiteSpace(workerResp.AccessKey) && workerResp.AccessKey != prep.AccessKey;
        var confirmed = workerResp.Authorized && workerResp.AccessKey == prep.AccessKey
            && !string.IsNullOrWhiteSpace(workerResp.Protocol);
        var status = confirmed ? "authorized" : mismatch || workerResp.Authorized ? "pending"
            : workerResp.StatusCode is 0 or 103 or 104 or 105 or 106 or 108 or 109 or 204 or 539 ? "pending" : "rejected";
        var finalAccessKey = prep.AccessKey;
        FiscalMessageItem[] messages =
        [
            new(workerResp.StatusCode.ToString(CultureInfo.InvariantCulture), workerResp.Reason)
        ];
        var messagesJson = JsonSerializer.Serialize(messages, AppJsonContext.Default.FiscalMessageItemArray);
        if (status == "pending")
            return await FinishInvoiceAsync(db, caller, docId, status, null, null, messagesJson, null, null, ct);

        string? xmlPath = null;
        if (!string.IsNullOrWhiteSpace(workerResp.AuthorizedXml))
        {
            xmlPath = $"tenants/{caller.CompanyId}/fiscal/{kind}/{docId}.xml";
            await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(workerResp.AuthorizedXml), "application/xml", "private, max-age=31536000", ct);
        }

        var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfeAsync(
            kind,
            prep.BuildContext.Series.ToString(CultureInfo.InvariantCulture),
            prep.BuildContext.Number.ToString(CultureInfo.InvariantCulture),
            finalAccessKey,
            prep.Environment,
            status,
            prep.BuildContext.EmitterLegalName,
            prep.BuildContext.EmitterCnpj,
            prep.BuildContext.CustomerName ?? "Consumidor",
            prep.BuildContext.TotalAmount,
            prep.SaleCode, ct);
        var pdfPath = $"tenants/{caller.CompanyId}/fiscal/{kind}/{docId}.pdf";
        await storage.PutAsync(pdfPath, pdfBytes, "application/pdf", "private, max-age=31536000", ct);

        return await FinishInvoiceAsync(db, caller, docId, status, null, workerResp.Protocol,
            messagesJson, xmlPath, pdfPath, ct);
    }
}
