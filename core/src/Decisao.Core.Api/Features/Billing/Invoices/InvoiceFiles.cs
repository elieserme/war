using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static Task<IResult> GetInvoiceNfsePdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetInvoiceNfseFileAsync(ctx, id, "pdf", db, storage, settings, ct);

    private static Task<IResult> GetInvoiceNfseXmlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetInvoiceNfseFileAsync(ctx, id, "xml", db, storage, settings, ct);

    private static async Task<IResult> GetInvoiceNfseFileAsync(
        HttpContext ctx,
        Guid id,
        string fileKind,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "billing.manage", ct);

        var doc = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, invoice_number, number, customer_name, amount, xml_path, pdf_path, status
                from platform_fiscal_document
                where invoice_id = $1 and company_id = $2 and status in ('authorized', 'cancelling', 'cancelled')
                order by created_at desc
                limit 1
                """);
            await using var r = await cmd.ExecuteReaderAsync([id, caller.CompanyId], cancellationToken: token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("NFS-e da fatura");

            return (
                Id: r.GetGuid(0),
                InvoiceNumber: r.GetInt64(1),
                Number: r.IsDBNull(2) ? null : r.GetString(2),
                CustomerName: r.IsDBNull(3) ? null : r.GetString(3),
                Amount: r.GetDecimal(4),
                XmlPath: r.IsDBNull(5) ? null : r.GetString(5),
                PdfPath: r.IsDBNull(6) ? null : r.GetString(6),
                Status: r.GetString(7));
        }, ct);

        var path = fileKind == "xml" ? doc.XmlPath : doc.PdfPath;
        if (string.IsNullOrEmpty(path))
        {
            if (fileKind == "pdf")
            {
                var (providerName, providerCnpj, description) = await db.ReadGlobalAsync(async (conn, token) =>
                {
                    var pCmd = conn.Sql("""
                        select coalesce(legal_name, 'decisao.net'),
                               coalesce(cnpj, '00000000000000'),
                               coalesce(nullif(nfse_description, ''), 'Licença de uso do software decisao.net (SaaS)')
                        from platform_fiscal_settings
                        where id = 1
                        """);
                    await using var r = await pCmd.ExecuteReaderAsync([], cancellationToken: token);
                    if (await r.ReadAsync(token))
                        return (r.GetString(0), r.GetString(1), r.GetString(2));
                    return ("decisao.net", "00000000000000", "Licença de uso do software decisao.net (SaaS)");
                }, ct);

                var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(new DanfsePreviewRequest(
                    Number: doc.Number ?? doc.InvoiceNumber.ToString(CultureInfo.InvariantCulture),
                    ProviderName: providerName,
                    ProviderCnpj: providerCnpj,
                    CustomerName: doc.CustomerName ?? caller.CompanyId,
                    ServiceDescription: $"{description} — Fatura {doc.InvoiceNumber}",
                    Amount: doc.Amount), ct);

                path = $"platform/fiscal/nfse/{doc.Id}.pdf";
                await storage.PutAsync(path, pdfBytes, "application/pdf", "private, max-age=86400", ct);

                await db.WriteGlobalAsync(async (conn, tx, token) =>
                {
                    await conn.Sql("update platform_fiscal_document set pdf_path = $1, updated_at = $2 where id = $3", tx).ExecuteAsync([path, DateTimeOffset.UtcNow, doc.Id], token);
                    return true;
                }, ct);
            }
            else
            {
                throw ProblemException.NotFound("XML da NFS-e da fatura não disponível.");
            }
        }

        var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
        var fileLabel = doc.Number ?? $"Fatura-{doc.InvoiceNumber}";
        var response = new JsonObject
        {
            ["url"] = storage.GetUrl(path, ttl),
            ["fileName"] = $"nfse-{fileLabel}.{fileKind}"
        };
        return Results.Json(response, AppJsonContext.Default.JsonObject);
    }
}
