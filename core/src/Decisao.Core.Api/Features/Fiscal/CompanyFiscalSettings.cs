using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalEndpoints
{
    private static async Task<IResult> GetSettingsAsync(HttpContext ctx, DbSession db, AppSettings config, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        ctx.Response.Headers.CacheControl = "no-store";
        var response = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var settings = await LoadSettingsAsync(conn, null, caller, token);
            return await CompanyFiscalContract.ViewAsync(conn, caller, settings, !string.IsNullOrWhiteSpace(config.FiscalWorkerSecret), token);
        }, ct);
        return TypedResults.Ok(response);
    }

    private static async Task<FiscalSettingsResponse> LoadSettingsAsync(NpgsqlConnection conn,
        NpgsqlTransaction? tx, CallerContext caller, CancellationToken token)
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
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
            """, conn, tx);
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
    }

    private static async Task<IResult> UpdateSettingsAsync(
        HttpContext ctx,
        JsonObject body,
        DbSession db,
        SecretSealer sealer,
        AppSettings config,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var mutex = tx.CreateCommand("""
            select id from company where tenant_id = $1 and company_uuid = $2 and deleted_at is null for update
            """);
        mutex.Parameters.AddWithValue(caller.TenantId);
        mutex.Parameters.AddWithValue(caller.CompanyUuid);
        if (await mutex.ExecuteScalarAsync(ct) is null) throw ProblemException.NotFound();
        var current = await LoadSettingsAsync(tx.Connection, tx.Transaction, caller, ct);
        var (req, clearCsc) = CompanyFiscalContract.Parse(body, current);
        ValidateEnvironment("nfeEnvironment", req.NfeEnvironment);
        ValidateEnvironment("nfceEnvironment", req.NfceEnvironment);
        ValidateEnvironment("nfseEnvironment", req.NfseEnvironment);

        if (req.NfceEnabled && req.NfceEnvironment == "homologacao")
            await FiscalSeries.RequireCentralAsync(tx, caller, req.NfceSeries, ct);

        var sealedCsc = string.IsNullOrWhiteSpace(req.NfceCsc) ? null : sealer.SealString(req.NfceCsc.Trim());

        await using var cmd = tx.CreateCommand("""
            insert into fiscal_settings (
                company_uuid, nfe_enabled, nfe_environment, nfe_series, nfe_next_number_homologacao, nfe_next_number_producao,
                nfe_operation_nature, nfe_cfop_internal, nfe_cfop_interstate, nfe_additional_info,
                nfce_enabled, nfce_environment, nfce_series, nfce_next_number_homologacao, nfce_next_number_producao,
                nfce_csc_id, nfce_csc_sealed,
                nfse_enabled, nfse_environment, nfse_national_code, nfse_municipal_code, nfse_iss_rate, nfse_special_regime,
                created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23, $24, $25, $24, $25)
            on conflict (company_uuid) do update set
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
                nfce_csc_sealed = case when $26 then null else coalesce(excluded.nfce_csc_sealed, fiscal_settings.nfce_csc_sealed) end,
                nfse_enabled = excluded.nfse_enabled,
                nfse_environment = excluded.nfse_environment,
                nfse_national_code = excluded.nfse_national_code,
                nfse_municipal_code = excluded.nfse_municipal_code,
                nfse_iss_rate = excluded.nfse_iss_rate,
                nfse_special_regime = excluded.nfse_special_regime,
                updated_at = excluded.updated_at,
                updated_by = excluded.updated_by
            where fiscal_settings.tenant_id = public.core_tenant($1)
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
        cmd.Parameters.AddWithValue(clearCsc);

        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        return await GetSettingsAsync(ctx, db, config, ct);
    }
}
