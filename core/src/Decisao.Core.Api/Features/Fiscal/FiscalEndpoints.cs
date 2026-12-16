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

public static class FiscalEndpoints
{
    public static void MapFiscalEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/fiscal").WithTags("Fiscal");

        group.MapGet("/status", GetEngineStatusAsync)
            .WithSummary("Check local NFS-e (OpenAC.Net) and NF-e/NFC-e (FiscalWorker/Unimake.DFe) status");

        group.MapGet("/settings", GetSettingsAsync)
            .WithSummary("Get company fiscal settings");

        group.MapPut("/settings", UpdateSettingsAsync)
            .WithSummary("Update company fiscal settings");

        group.MapPut("/certificate", UploadCertificateAsync)
            .WithSummary("Validate and store company A1 digital certificate locally (AES-GCM sealed)");

        group.MapDelete("/certificate", DeleteCertificateAsync)
            .WithSummary("Remove stored company A1 certificate");

        group.MapGet("/cities/{ibge}", LookupCityAsync)
            .WithSummary("Lookup municipality NFS-e provider locally via OpenAC.Net.NFSe");

        group.MapPost("/danfse/preview", PreviewDanfsePdfAsync)
            .WithSummary("Generate an in-memory DANFSe PDF using PDFsharp 6.x (Native AOT)");
    }

    private static async Task<IResult> GetEngineStatusAsync(
        HttpContext ctx,
        LocalNfseService nfse,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var workerReachable = await worker.PingAsync(ct);

        return Results.Ok(new FiscalEngineStatusResponse(
            Mode: "local-hybrid-aot",
            NfseEngine: "OpenAC.Net.NFSe + OpenAC.Net.NFSe.Nacional (Native AOT)",
            NfseMunicipalitiesLoaded: nfse.LoadedMunicipalitiesCount,
            NfeWorkerReachable: workerReachable,
            NfeEngine: "Unimake.DFe (Decisao.Core.FiscalWorker JIT)"));
    }

    private static async Task<IResult> GetSettingsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var response = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select nfe_enabled, nfe_environment, nfe_series, nfe_next_number_homologacao, nfe_next_number_producao,
                       nfe_operation_nature, nfe_cfop_internal, nfe_cfop_interstate, nfe_additional_info,
                       nfce_enabled, nfce_environment, nfce_series, nfce_next_number_homologacao, nfce_next_number_producao,
                       nfce_csc_id, (nfce_csc_sealed is not null),
                       nfse_enabled, nfse_environment, nfse_provider, nfse_national_code, nfse_municipal_code,
                       nfse_iss_rate, nfse_special_regime,
                       certificate_subject, certificate_cnpj, certificate_issuer, certificate_serial,
                       certificate_thumbprint, certificate_valid_from, certificate_valid_until, certificate_uploaded_at
                from fiscal_settings
                where tenant_id = $1
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);

            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                return DefaultSettingsResponse();

            FiscalCertificateSummary? cert = r.IsDBNull(27)
                ? null
                : new FiscalCertificateSummary(
                    r.IsDBNull(23) ? null : r.GetString(23),
                    r.IsDBNull(24) ? null : r.GetString(24),
                    r.IsDBNull(25) ? null : r.GetString(25),
                    r.IsDBNull(26) ? null : r.GetString(26),
                    r.GetString(27),
                    r.IsDBNull(28) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(28)),
                    r.IsDBNull(29) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(29)),
                    r.IsDBNull(30) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(30)));

            return new FiscalSettingsResponse(
                r.GetBoolean(0), r.GetString(1), r.GetInt16(2), r.GetInt32(3), r.GetInt32(4),
                r.GetString(5), r.GetString(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8),
                r.GetBoolean(9), r.GetString(10), r.GetInt16(11), r.GetInt32(12), r.GetInt32(13),
                r.IsDBNull(14) ? null : r.GetInt32(14), r.GetBoolean(15),
                r.GetBoolean(16), r.GetString(17), r.IsDBNull(18) ? null : r.GetString(18),
                r.IsDBNull(19) ? null : r.GetString(19), r.IsDBNull(20) ? null : r.GetString(20),
                r.IsDBNull(21) ? null : r.GetDecimal(21), r.GetInt16(22), cert);
        }, ct);

        return Results.Ok(response);
    }

    private static async Task<IResult> UpdateSettingsAsync(
        HttpContext ctx,
        UpdateFiscalSettingsRequest req,
        DbSession db,
        SecretSealer sealer,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        ValidateEnvironment("nfeEnvironment", req.NfeEnvironment);
        ValidateEnvironment("nfceEnvironment", req.NfceEnvironment);
        ValidateEnvironment("nfseEnvironment", req.NfseEnvironment);

        var sealedCsc = string.IsNullOrWhiteSpace(req.NfceCsc) ? null : sealer.SealString(req.NfceCsc.Trim());

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        await using var cmd = tx.CreateCommand("""
            insert into fiscal_settings (
                tenant_id, nfe_enabled, nfe_environment, nfe_series, nfe_next_number_homologacao, nfe_next_number_producao,
                nfe_operation_nature, nfe_cfop_internal, nfe_cfop_interstate, nfe_additional_info,
                nfce_enabled, nfce_environment, nfce_series, nfce_next_number_homologacao, nfce_next_number_producao,
                nfce_csc_id, nfce_csc_sealed,
                nfse_enabled, nfse_environment, nfse_national_code, nfse_municipal_code, nfse_iss_rate, nfse_special_regime,
                created_at, created_by, updated_at, updated_by)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23, $24, $25, $24, $25)
            on conflict (tenant_id) do update set
                nfe_enabled = excluded.nfe_enabled,
                nfe_environment = excluded.nfe_environment,
                nfe_series = excluded.nfe_series,
                nfe_next_number_homologacao = excluded.nfe_next_number_homologacao,
                nfe_next_number_producao = excluded.nfe_next_number_producao,
                nfe_operation_nature = excluded.nfe_operation_nature,
                nfe_cfop_internal = excluded.nfe_cfop_internal,
                nfe_cfop_interstate = excluded.nfe_cfop_interstate,
                nfe_additional_info = excluded.nfe_additional_info,
                nfce_enabled = excluded.nfce_enabled,
                nfce_environment = excluded.nfce_environment,
                nfce_series = excluded.nfce_series,
                nfce_next_number_homologacao = excluded.nfce_next_number_homologacao,
                nfce_next_number_producao = excluded.nfce_next_number_producao,
                nfce_csc_id = excluded.nfce_csc_id,
                nfce_csc_sealed = coalesce(excluded.nfce_csc_sealed, fiscal_settings.nfce_csc_sealed),
                nfse_enabled = excluded.nfse_enabled,
                nfse_environment = excluded.nfse_environment,
                nfse_national_code = excluded.nfse_national_code,
                nfse_municipal_code = excluded.nfse_municipal_code,
                nfse_iss_rate = excluded.nfse_iss_rate,
                nfse_special_regime = excluded.nfse_special_regime,
                updated_at = excluded.updated_at,
                updated_by = excluded.updated_by
            """);

        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(req.NfeEnabled);
        cmd.Parameters.AddWithValue(req.NfeEnvironment);
        cmd.Parameters.AddWithValue(req.NfeSeries);
        cmd.Parameters.AddWithValue(req.NfeNextNumberHomologacao);
        cmd.Parameters.AddWithValue(req.NfeNextNumberProducao);
        cmd.Parameters.AddWithValue(req.NfeOperationNature.Trim());
        cmd.Parameters.AddWithValue(req.NfeCfopInternal.Trim());
        cmd.Parameters.AddWithValue(req.NfeCfopInterstate.Trim());
        cmd.Parameters.AddWithValue((object?)req.NfeAdditionalInfo ?? DBNull.Value);
        cmd.Parameters.AddWithValue(req.NfceEnabled);
        cmd.Parameters.AddWithValue(req.NfceEnvironment);
        cmd.Parameters.AddWithValue(req.NfceSeries);
        cmd.Parameters.AddWithValue(req.NfceNextNumberHomologacao);
        cmd.Parameters.AddWithValue(req.NfceNextNumberProducao);
        cmd.Parameters.AddWithValue(req.NfceCscId.HasValue ? (object)req.NfceCscId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue((object?)sealedCsc ?? DBNull.Value);
        cmd.Parameters.AddWithValue(req.NfseEnabled);
        cmd.Parameters.AddWithValue(req.NfseEnvironment);
        cmd.Parameters.AddWithValue((object?)req.NfseNationalCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)req.NfseMunicipalCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue(req.NfseIssRate.HasValue ? (object)req.NfseIssRate.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(req.NfseSpecialRegime);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.UserId);

        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        return await GetSettingsAsync(ctx, db, ct);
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

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        await using var cmd = tx.CreateCommand("""
            insert into fiscal_settings (
                tenant_id, certificate_subject, certificate_cnpj, certificate_issuer, certificate_serial,
                certificate_thumbprint, certificate_valid_from, certificate_valid_until, certificate_uploaded_at,
                created_at, created_by, updated_at, updated_by)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $9, $10, $9, $10)
            on conflict (tenant_id) do update set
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
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        await using var cmd = tx.CreateCommand("""
            update fiscal_settings
            set certificate_subject = null, certificate_cnpj = null, certificate_issuer = null,
                certificate_serial = null, certificate_thumbprint = null, certificate_valid_from = null,
                certificate_valid_until = null, certificate_uploaded_at = null,
                updated_at = $1, updated_by = $2
            where tenant_id = $3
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
        return Results.Ok(nfse.LookupCity(ibge));
    }

    private static async Task<IResult> PreviewDanfsePdfAsync(HttpContext ctx, DanfsePreviewRequest req, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var pdfBytes = PdfDocumentRenderer.RenderSimpleDanfse(req);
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
