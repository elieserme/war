using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record FiscalSeriesInput(string? Environment, int Model, int Series, Guid? TerminalId);
public sealed record FiscalSeriesView(Guid Id, string Environment, int Model, int Series, Guid? TerminalId, int LastNumber);
public sealed record OfflineProfileView(Guid StoreId, Guid SeriesId, Guid TerminalId, int Series, int LastNumber,
    string Cnpj, string LegalName, string Regime, string StateRegistration, string Municipality, int Revision, string Fingerprint);

internal static class FiscalSeries
{
    internal static async Task<IResult> CreateAsync(Guid storeId, FiscalSeriesInput input, HttpContext ctx,
        DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        if (input.Environment != "homologation" || input.Model is not (55 or 65) || input.Series is < 1 or > 889 ||
            input.TerminalId is Guid id && (input.Model != 65 || !DocumentValidator.IsUuidV7(id) || id.Variant is < 8 or > 11))
            throw InvalidSeries();

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var issuer = tx.CreateCommand("""
            select i.cnpj, i.state = 'SP' and nullif(btrim(i.state_registration),'') is not null
            from fiscal_issuer i
            join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
            where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
              and i.deleted_at is null and s.deleted_at is null
            for share of s, i
            """);
        EstablishmentProfile.BindStore(issuer, caller, storeId);
        string cnpj;
        await using (var r = await issuer.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
            if (input.TerminalId.HasValue && !r.GetBoolean(1)) throw InvalidSeries();
            cnpj = r.GetString(0);
        }
        if (input.TerminalId is Guid terminal)
        {
            await using var device = tx.CreateCommand("""
                select 1 from sync_device
                where tenant_id = $1 and company_uuid = $2 and id = $3 and user_id = $4
                  and revoked_at is null and deleted_at is null for share
                """);
            device.Parameters.AddWithValue(caller.TenantId);
            device.Parameters.AddWithValue(caller.CompanyUuid);
            device.Parameters.AddWithValue(terminal);
            device.Parameters.AddWithValue(caller.UserId);
            if (await device.ExecuteScalarAsync(ct) is null) throw InvalidSeries();
        }

        if (input.Model == 65 && cnpj == caller.CompanyId)
        {
            // Serialize with company settings/emission and the classic station allocator.
            await using var company = tx.CreateCommand("""
                select id from company where tenant_id = $1 and company_uuid = $2 and deleted_at is null for no key update
                """);
            company.Parameters.AddWithValue(caller.TenantId);
            company.Parameters.AddWithValue(caller.CompanyUuid);
            if (await company.ExecuteScalarAsync(ct) is null) throw ProblemException.NotFound();
            await LockStationsAsync(tx, caller, ct);
            await using var used = tx.CreateCommand("""
                select 1 from nfce_station where tenant_id = $1 and company_uuid = $2 and series = $3
                union all
                select 1 from fiscal_document where tenant_id = $1 and company_uuid = $2
                    and kind = 'nfce' and environment = 'homologacao' and series = $3::integer::text
                union all
                select 1 from fiscal_event where tenant_id = $1 and company_uuid = $2 and kind = 'inutilization'
                    and model = 65 and environment = 'homologacao' and series = $3
                union all
                select 1 from fiscal_settings where tenant_id = $1 and company_uuid = $2 and deleted_at is null
                    and nfce_series = $3 and (nfce_next_number_homologacao > 1
                        or ($4 and nfce_enabled and nfce_environment = 'homologacao'))
                limit 1
                """);
            used.Parameters.AddWithValue(caller.TenantId);
            used.Parameters.AddWithValue(caller.CompanyUuid);
            used.Parameters.AddWithValue(input.Series);
            used.Parameters.AddWithValue(input.TerminalId.HasValue);
            if (await used.ExecuteScalarAsync(ct) is not null)
                throw ProblemException.Conflict("series_conflict", "Série já usada pela empresa.");
        }

        var view = new FiscalSeriesView(Guid.CreateVersion7(), input.Environment, input.Model, input.Series, input.TerminalId, 0);
        await using var cmd = tx.CreateCommand("""
            insert into fiscal_series (tenant_id, company_uuid, store_id, id, cnpj, environment, model, series, terminal_id)
            values ($1,$2,$3,$4,$5,$6,$7,$8,$9)
            on conflict (tenant_id,company_uuid,cnpj,environment,model,series) do nothing
            """);
        EstablishmentProfile.BindStore(cmd, caller, storeId);
        cmd.Parameters.AddWithValue(view.Id);
        cmd.Parameters.AddWithValue(cnpj);
        cmd.Parameters.AddWithValue(view.Environment);
        cmd.Parameters.AddWithValue(view.Model);
        cmd.Parameters.AddWithValue(view.Series);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)view.TerminalId ?? DBNull.Value);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1)
            throw ProblemException.Conflict("series_conflict", "Série já cadastrada para este CNPJ e modelo.");
        await tx.AuditAsync("FiscalSeries", view.Id, AuditRevType.Create,
            JsonSerializer.Serialize(view, AppJsonContext.Default.FiscalSeriesView), ct);
        await tx.CommitAsync(ct);
        return TypedResults.Json(view, AppJsonContext.Default.FiscalSeriesView, statusCode: 201);
    }

    internal static async Task LockStationsAsync(DbWriteTx tx, CallerContext caller, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("select pg_advisory_xact_lock(hashtext($1))");
        cmd.Parameters.AddWithValue("nfce_station:" + caller.CompanyId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    internal static async Task RequireCentralAsync(DbWriteTx tx, CallerContext caller, int series, CancellationToken ct)
    {
        // Keep historical reservations even if the terminal or store has been removed.
        await using var cmd = tx.CreateCommand("""
            select 1 from fiscal_series where tenant_id = $1 and company_uuid = $2 and cnpj = $3
              and environment = 'homologation' and model = 65 and series = $4 and terminal_id is not null
            """);
        cmd.Parameters.AddWithValue(caller.TenantId);
        cmd.Parameters.AddWithValue(caller.CompanyUuid);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(series);
        if (await cmd.ExecuteScalarAsync(ct) is not null)
            throw ProblemException.Conflict("terminal_owned_series", "Série reservada a um terminal.");
    }

    internal static async Task<IResult> OfflineAsync(Guid storeId, Guid id, HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        caller.Require("fiscal.issue");
        caller.Require("sales.offline");
        ctx.Response.Headers.CacheControl = "no-store";
        var profile = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select f.terminal_id, f.series, f.last_number, i.cnpj, c.legal_name, i.regime, i.state_registration,
                       i.municipality, i.revision, a.fingerprint, i.state, d.user_id, d.revoked_at
                from fiscal_series f
                join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (f.tenant_id,f.company_uuid,f.store_id)
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                join company c on (c.tenant_id,c.company_uuid) = (i.tenant_id,i.company_uuid)
                left join sync_device d on (d.tenant_id,d.company_uuid,d.id) = (f.tenant_id,f.company_uuid,f.terminal_id)
                    and d.deleted_at is null
                left join store_certificate a on (a.tenant_id,a.company_uuid,a.id) = (i.tenant_id,i.company_uuid,i.id)
                    and a.deleted_at is null and a.valid_from <= now() and a.valid_until > now()
                where f.tenant_id = $1 and f.company_uuid = $2 and f.store_id = $3 and f.id = $4
                    and f.deleted_at is null and i.deleted_at is null and s.deleted_at is null and c.deleted_at is null
                """, conn);
            EstablishmentProfile.BindStore(cmd, caller, storeId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
            if (r.IsDBNull(0) || r.GetString(10) != "SP" || r.IsDBNull(6) || string.IsNullOrWhiteSpace(r.GetString(6)))
                throw new ProblemException(422, "invalid_offline_series", "Série offline inválida", "Confira o emitente e o terminal.");
            if (r.IsDBNull(11) || r.GetGuid(11) != caller.UserId)
                throw ProblemException.Conflict("device_conflict", "Terminal indisponível para esta conta.");
            if (!r.IsDBNull(12)) throw new ProblemException(401, "device_revoked", "Terminal revogado", "Confira o cadastro do terminal.");
            if (r.IsDBNull(9)) throw ProblemException.Conflict("certificate_required", "Importe um A1 válido para esta loja.");
            return new OfflineProfileView(storeId, id, r.GetGuid(0), r.GetInt32(1), r.GetInt32(2), r.GetString(3),
                r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetInt32(8), r.GetString(9));
        }, ct);
        return TypedResults.Ok(profile);
    }

    private static ProblemException InvalidSeries() =>
        new(422, "invalid_series", "Série inválida", "Confira o modelo, o ambiente, a série e o terminal ativo.");
}
