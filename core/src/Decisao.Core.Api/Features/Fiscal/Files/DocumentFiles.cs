using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static Task<IResult> GetDocumentPdfUrlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetDocumentFileUrlAsync(ctx, id, "pdf", db, storage, settings, ct);

    private static Task<IResult> GetDocumentXmlUrlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetDocumentFileUrlAsync(ctx, id, "xml", db, storage, settings, ct);

    private static async Task<IResult> GetDocumentFileUrlAsync(
        HttpContext ctx,
        Guid id,
        string fileKind,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);

        if (doc.Status is not ("authorized" or "cancelling" or "cancelled"))
            throw InvalidStatus(doc.Status, "baixar");

        var path = fileKind == "xml" ? doc.XmlPath : doc.PdfPath;
        if (string.IsNullOrEmpty(path))
        {
            if (fileKind == "pdf")
            {
                var emitterName = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
                {
                    var cmd = conn.Sql("select legal_name from company where id = $1");
                    return (await cmd.ExecuteScalarAsync([caller.CompanyId], token) as string) ?? caller.CompanyId;
                }, ct);

                var pdfBytes = doc.Kind == "nfse"
                    ? await PdfDocumentRenderer.RenderSimpleDanfseAsync(new DanfsePreviewRequest(
                        Number: doc.Number ?? "0",
                        ProviderName: emitterName,
                        ProviderCnpj: caller.CompanyId,
                        CustomerName: doc.CustomerName ?? "Tomador",
                        ServiceDescription: $"Referente ao documento {doc.SourceCode}",
                        Amount: doc.Amount), ct)
                    : await PdfDocumentRenderer.RenderSimpleDanfeAsync(
                        doc.Kind,
                        doc.Series ?? "1",
                        doc.Number ?? "0",
                        doc.AccessKey,
                        doc.Environment,
                        doc.Status,
                        emitterName,
                        caller.CompanyId,
                        doc.CustomerName ?? "Consumidor",
                        doc.Amount,
                        doc.SourceCode, ct);

                path = $"tenants/{caller.CompanyId}/fiscal/{doc.Kind}/{doc.Id}.pdf";
                await storage.PutAsync(path, pdfBytes, "application/pdf", "private, max-age=86400", ct);

                await using var tx = await db.BeginWriteAsync(caller, ct);
                await tx.Sql("update fiscal_document set pdf_path = $1, updated_at = $2 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null) and id = $4").ExecuteAsync([path, tx.Now, caller.CompanyId, id], ct);
                await tx.CommitAsync(ct);
            }
            else
            {
                throw ProblemException.NotFound("XML do documento fiscal não disponível.");
            }
        }

        var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
        var result = new JsonObject
        {
            ["url"] = storage.GetUrl(path, ttl),
            ["fileName"] = $"{doc.Kind}-{doc.Number ?? doc.SourceCode}.{fileKind}"
        };
        return Results.Json(result, AppJsonContext.Default.JsonObject);
    }
}
