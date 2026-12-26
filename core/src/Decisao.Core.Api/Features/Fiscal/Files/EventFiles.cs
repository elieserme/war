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
    private static Task<IResult> GetEventPdfUrlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetEventFileUrlAsync(ctx, id, "pdf", db, storage, settings, ct);

    private static Task<IResult> GetEventXmlUrlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetEventFileUrlAsync(ctx, id, "xml", db, storage, settings, ct);

    private static async Task<IResult> GetEventFileUrlAsync(
        HttpContext ctx,
        Guid id,
        string fileKind,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var ev = await LoadEventRowAsync(db, caller.CompanyId, id, ct);

        if (ev.Status != "registered")
            throw InvalidStatus(ev.Status, "baixar");

        var path = fileKind == "xml" ? ev.XmlPath : ev.PdfPath;
        if (string.IsNullOrEmpty(path))
        {
            if (fileKind == "pdf")
            {
                var companyName = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
                {
                    var cmd = conn.Sql("select legal_name from company where id = $1");
                    return (await cmd.ExecuteScalarAsync([caller.CompanyId], token) as string) ?? caller.CompanyId;
                }, ct);

                var pdfBytes = await RenderEventPdfAsync(ev, companyName, caller.CompanyId, ct);
                path = $"tenants/{caller.CompanyId}/fiscal/event/{ev.Id}.pdf";
                await storage.PutAsync(path, pdfBytes, "application/pdf", "private, max-age=86400", ct);

                await using var tx = await db.BeginWriteAsync(caller, ct);
                await tx.Sql("update fiscal_event set pdf_path = $1, updated_at = $2 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null) and id = $4").ExecuteAsync([path, tx.Now, caller.CompanyId, id], ct);
                await tx.CommitAsync(ct);
            }
            else
            {
                throw ProblemException.NotFound("XML do evento fiscal não disponível.");
            }
        }

        var baseName = ev.Kind == "correction" && ev.Sequence.HasValue
            ? $"cce-{ev.Sequence.Value}"
            : ev.Kind == "inutilization"
                ? $"inutilizacao-{ev.NumberStart}-{ev.NumberEnd}"
                : $"cce-{ev.Id.ToString()[..8]}";

        var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
        var result = new JsonObject
        {
            ["url"] = storage.GetUrl(path, ttl),
            ["fileName"] = $"{baseName}.{fileKind}"
        };
        return Results.Json(result, AppJsonContext.Default.JsonObject);
    }

    private static Task<byte[]> RenderEventPdfAsync(FiscalEventRow ev, string companyName, string cnpj, CancellationToken ct)
    {
        var correction = ev.Kind == "correction";
        var title = correction
            ? $"Carta de Correção Eletrônica (CC-e) #{ev.Sequence}"
            : $"Inutilização de Numeração ({(ev.Model == ModelNfce ? "NFC-e" : "NF-e")})";
        return PdfDocumentRenderer.RenderAsync(new FiscalSheet(title, PdfDocumentRenderer.Warning(ev.Environment),
            [$"Emitente: {companyName} (CNPJ: {cnpj})", $"Status: {ev.Status.ToUpperInvariant()}   Protocolo: {ev.Protocol ?? "-"}",
             correction ? $"Documento: {ev.DocumentId}   Sequência: {ev.Sequence}"
                : $"Modelo: {ev.Model}   Série: {ev.Series}   Faixa: {ev.NumberStart} a {ev.NumberEnd}   Ano: {ev.Year}",
             correction ? "Texto da Correção:" : "Justificativa:", ev.Text],
            $"Registrado em: {ev.CreatedAt.ToOffset(SaoPauloOffset):dd/MM/yyyy HH:mm:ss}"), ct);
    }
}
