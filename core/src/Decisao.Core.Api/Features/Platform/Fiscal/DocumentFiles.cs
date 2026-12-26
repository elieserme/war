using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static Task<IResult> GetFiscalDocumentPdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetFiscalDocumentFileCoreAsync(ctx, id, "pdf", db, storage, settings, ct);

    private static Task<IResult> GetFiscalDocumentXmlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetFiscalDocumentFileCoreAsync(ctx, id, "xml", db, storage, settings, ct);

    private static async Task<IResult> GetFiscalDocumentFileCoreAsync(
        HttpContext ctx,
        Guid id,
        string kind,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);

        var doc = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cmd = conn.Sql("""
                select d.id, d.kind, d.status, d.number, d.invoice_number, d.customer_name, d.amount,
                       d.xml_path, d.pdf_path, s.legal_name, s.cnpj
                from platform_fiscal_document d
                left join platform_fiscal_settings s on s.id = 1
                where d.id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: tok);
            if (!await r.ReadAsync(tok))
                throw ProblemException.NotFound("Documento fiscal não encontrado.");

            return (
                Id: r.GetGuid(0),
                DocKind: r.GetString(1),
                Status: r.GetString(2),
                Number: r.IsDBNull(3) ? null : r.GetString(3),
                InvoiceNumber: r.GetInt64(4),
                CustomerName: r.IsDBNull(5) ? "Tomador" : r.GetString(5),
                Amount: r.GetDecimal(6),
                XmlPath: r.IsDBNull(7) ? null : r.GetString(7),
                PdfPath: r.IsDBNull(8) ? null : r.GetString(8),
                ProviderName: r.IsDBNull(9) ? "decisao.net" : r.GetString(9),
                ProviderCnpj: r.IsDBNull(10) ? "00000000000000" : r.GetString(10));
        }, ct);

        if (doc.Status is not ("authorized" or "cancelling" or "cancelled"))
            throw ProblemException.Conflict("invalid_status", "Somente documentos autorizados ou cancelados possuem arquivo para download.");

        var path = kind == "xml" ? doc.XmlPath : doc.PdfPath;
        if (string.IsNullOrEmpty(path))
        {
            if (kind == "pdf")
            {
                var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(new DanfsePreviewRequest(
                    Number: doc.Number ?? doc.InvoiceNumber.ToString(CultureInfo.InvariantCulture),
                    ProviderName: doc.ProviderName,
                    ProviderCnpj: doc.ProviderCnpj,
                    CustomerName: doc.CustomerName,
                    ServiceDescription: $"Fatura {doc.InvoiceNumber} — {PlatformFiscalLogic.DefaultDescription}",
                    Amount: doc.Amount), ct);

                path = $"platform/fiscal/{doc.DocKind}/{doc.Id}.pdf";
                await storage.PutAsync(path, pdfBytes, "application/pdf", "private, max-age=86400", ct);
                await db.WriteGlobalAsync(async (conn, tx, tok) =>
                {
                    await conn.Sql("update platform_fiscal_document set pdf_path = $1 where id = $2", tx).ExecuteAsync([path, doc.Id], tok);
                    return true;
                }, ct);
            }
            else
            {
                throw ProblemException.NotFound("XML do documento fiscal não disponível.");
            }
        }

        var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
        var label = doc.Number ?? $"Fatura-{doc.InvoiceNumber}";
        return PlatformShared.JsonOk(new JsonObject
        {
            ["url"] = storage.GetUrl(path, ttl),
            ["fileName"] = $"{doc.DocKind}-{label}.{kind}"
        });
    }
}
