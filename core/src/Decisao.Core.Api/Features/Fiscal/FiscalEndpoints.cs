using System.Globalization;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalEndpoints
{
    public static void MapFiscalEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/fiscal").WithTags("Fiscal");
        EstablishmentProfile.Map(group);

        group.MapGet("/settings", GetSettingsAsync)
            .WithSummary("Get company fiscal settings").Produces<System.Text.Json.Nodes.JsonObject>();

        group.MapPut("/settings", UpdateSettingsAsync)
            .WithSummary("Update company fiscal settings").Produces<System.Text.Json.Nodes.JsonObject>();

        group.MapPut("/certificate", UploadCertificateAsync)
            .WithSummary("Validate and store company A1 digital certificate locally (AES-GCM sealed)");

        group.MapDelete("/certificate", DeleteCertificateAsync)
            .WithSummary("Remove stored company A1 certificate");

        group.MapGet("/cities/{ibge}", LookupCityAsync)
            .WithSummary("Lookup municipality NFS-e provider locally via OpenAC.Net.NFSe");
    }

    private static async Task<IResult> GetEngineStatusAsync(
        HttpContext ctx,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var workerReachable = await worker.PingAsync(ct);

        return Results.Ok(new FiscalEngineStatusResponse(
            Mode: "local-hybrid-aot",
            NfseEngine: "OpenAC.Net.NFSe (Decisao.Core.FiscalWorker JIT)",
            NfseMunicipalitiesLoaded: workerReachable ? (await worker.CityAsync(0, ct)).Count : 0,
            NfeWorkerReachable: workerReachable,
            NfeEngine: "Unimake.DFe (Decisao.Core.FiscalWorker JIT)"));
    }

    internal static string CertificateStorageKey(string tenantId) => $"tenants/{tenantId}/fiscal/certificate.sealed";

    private static async Task<IResult> UploadCertificateAsync(
        HttpContext ctx,
        UploadCertificateRequest req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        var normalizedBase64 = req.PfxBase64.Trim();
        byte[] pfxBytes;
        try
        {
            pfxBytes = Convert.FromBase64String(normalizedBase64);
        }
        catch
        {
            throw ProblemException.Invalid("pfxBase64", "Certificado em base64 inválido.");
        }

        // Local certificate validation using .NET BCL (no external ACBr API call)
        var summary = LocalNfseService.InspectCertificate(pfxBytes, req.Password);

        // Seal PFX + password with AES-256-GCM and store locally in IFileStorage for local NF-e/NFC-e/NFS-e emission
        var vaultJson = JsonSerializer.Serialize(
            new SealedCertificatePayload(normalizedBase64, req.Password),
            AppJsonContext.Default.SealedCertificatePayload);
        var sealedVault = sealer.SealString(vaultJson);
        await storage.PutAsync(
            CertificateStorageKey(caller.CompanyId),
            Encoding.UTF8.GetBytes(sealedVault),
            "application/octet-stream",
            "no-store",
            ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var cmd = tx.CreateCommand("""
            insert into fiscal_settings (
                company_uuid, certificate_subject, certificate_cnpj, certificate_issuer, certificate_serial,
                certificate_thumbprint, certificate_valid_from, certificate_valid_until, certificate_uploaded_at,
                created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $9, $10, $9, $10)
            on conflict (company_uuid) do update set
                certificate_subject = excluded.certificate_subject,
                certificate_cnpj = excluded.certificate_cnpj,
                certificate_issuer = excluded.certificate_issuer,
                certificate_serial = excluded.certificate_serial,
                certificate_thumbprint = excluded.certificate_thumbprint,
                certificate_valid_from = excluded.certificate_valid_from,
                certificate_valid_until = excluded.certificate_valid_until,
                certificate_uploaded_at = excluded.certificate_uploaded_at,
                updated_at = excluded.updated_at,
                updated_by = excluded.updated_by
            """);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue((object?)summary.Subject ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)summary.Cnpj ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)summary.Issuer ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)summary.Serial ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)summary.Thumbprint ?? DBNull.Value);
        cmd.Parameters.AddWithValue(DateTimeOffset.Parse(summary.ValidFrom!, CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue(DateTimeOffset.Parse(summary.ValidUntil!, CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.UserId);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        return Results.Ok(summary);
    }

    private static async Task<IResult> DeleteCertificateAsync(HttpContext ctx, DbSession db, IFileStorage storage, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var cmd = tx.CreateCommand("""
            update fiscal_settings
            set certificate_subject = null, certificate_cnpj = null, certificate_issuer = null,
                certificate_serial = null, certificate_thumbprint = null, certificate_valid_from = null,
                certificate_valid_until = null, certificate_uploaded_at = null,
                updated_at = $1, updated_by = $2
            where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3)
            """);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.UserId);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        await storage.DeleteAsync(CertificateStorageKey(caller.CompanyId), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> LookupCityAsync(HttpContext ctx, string ibge, LocalNfseService nfse, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        return Results.Ok(await nfse.LookupCityAsync(ibge, ct));
    }

    private static async Task<IResult> PreviewDanfsePdfAsync(HttpContext ctx, DanfsePreviewRequest req, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(req, ct);
        return Results.File(pdfBytes, "application/pdf", $"danfse-{req.Number}.pdf");
    }

    private static void ValidateEnvironment(string field, string value)
    {
        if (value is not ("homologacao" or "producao"))
            throw ProblemException.Invalid(field, "Ambiente deve ser 'homologacao' ou 'producao'.");
    }

    private static FiscalSettingsResponse DefaultSettingsResponse() => new(
        NfeEnabled: false, NfeEnvironment: "homologacao", NfeSeries: 1, NfeNextNumberHomologacao: 1, NfeNextNumberProducao: 1,
        NfeOperationNature: "Venda de mercadoria", NfeCfopInternal: "5102", NfeCfopInterstate: "6102", NfeAdditionalInfo: null,
        NfceEnabled: false, NfceEnvironment: "homologacao", NfceSeries: 1, NfceNextNumberHomologacao: 1, NfceNextNumberProducao: 1,
        NfceCscId: null, NfceHasCsc: false,
        NfseEnabled: false, NfseEnvironment: "homologacao", NfseProvider: null, NfseNationalCode: null, NfseMunicipalCode: null,
        NfseIssRate: null, NfseSpecialRegime: 0, Certificate: null);

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
