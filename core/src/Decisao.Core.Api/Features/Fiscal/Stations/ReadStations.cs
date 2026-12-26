using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> ListNfceStationsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);

        var result = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var meta = await LoadStationCompanyMetaAsync(conn, caller.CompanyId, token);
            var stations = new List<NfceStationRow>();
            {
                var cmd = conn.Sql("""
                    select id, name, series, seen_at, created_at
                    from nfce_station
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                    order by series asc
                    """);
                await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid], cancellationToken: token);
                while (await r.ReadAsync(token))
                {
                    stations.Add(new NfceStationRow(
                        r.GetGuid(0),
                        r.GetString(1),
                        r.GetInt16(2),
                        r.GetFieldValue<DateTimeOffset>(3),
                        r.GetFieldValue<DateTimeOffset>(4)));
                }
            }

            var arr = new JsonArray();
            foreach (var st in stations)
                arr.Add((JsonNode)await BuildStationViewAsync(conn, caller.CompanyId, st, meta, token));
            return arr;
        }, ct);

        return Results.Json(result, AppJsonContext.Default.JsonArray);
    }

    private static async Task<IResult> GetNfceStationAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);

        var view = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var meta = await LoadStationCompanyMetaAsync(conn, caller.CompanyId, token);
            NfceStationRow? st = null;
            {
                var cmd = conn.Sql("""
                    select id, name, series, seen_at, created_at
                    from nfce_station
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and id = $3
                    """);
                await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: token);
                if (await r.ReadAsync(token))
                {
                    st = new NfceStationRow(
                        r.GetGuid(0),
                        r.GetString(1),
                        r.GetInt16(2),
                        r.GetFieldValue<DateTimeOffset>(3),
                        r.GetFieldValue<DateTimeOffset>(4));
                }
            }

            if (st is null)
                throw ProblemException.NotFound("Estação NFC-e");

            return await BuildStationViewAsync(conn, caller.CompanyId, st, meta, token);
        }, ct);

        return Results.Json(view, AppJsonContext.Default.JsonObject);
    }

    private sealed record NfceStationRow(
        Guid Id,
        string Name,
        short Series,
        DateTimeOffset SeenAt,
        DateTimeOffset CreatedAt);

    private sealed record StationCompanyMeta(
        string? CityIbgeCode,
        bool NfceEnabled,
        string NfceEnvironment,
        string? QrCodeUrl,
        string? ConsultUrl);

    private static async Task<StationCompanyMeta> LoadStationCompanyMetaAsync(NpgsqlConnection conn, string tenantId, CancellationToken ct)
    {
        string? cityIbge = null;
        var nfceEnabled = false;
        var nfceEnv = "homologacao";

        {
            var cmd = conn.Sql("""
                select c.city_ibge_code, coalesce(fs.nfce_enabled, false), coalesce(fs.nfce_environment, 'homologacao')
                from company c
                left join fiscal_settings fs on fs.company_uuid = c.company_uuid
                where c.id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([tenantId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound("Empresa");
            cityIbge = r.IsDBNull(0) ? null : r.GetString(0);
            nfceEnabled = r.GetBoolean(1);
            nfceEnv = r.GetString(2);
        }

        string? qrCodeUrl = null;
        string? consultUrl = null;
        {
            var urlCmd = conn.Sql("""
                select qr_code, consult_url
                from fiscal_document
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and kind = 'nfce' and environment = $2
                  and qr_code is not null and consult_url is not null
                order by (authorized_at is null), authorized_at desc
                limit 1
                """);
            await using var r = await urlCmd.ExecuteReaderAsync([tenantId, nfceEnv], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                var rawQr = r.GetString(0);
                var qIdx = rawQr.IndexOf('?', StringComparison.Ordinal);
                qrCodeUrl = qIdx >= 0 ? rawQr[..qIdx] : rawQr;
                consultUrl = r.GetString(1);
            }
        }

        return new StationCompanyMeta(cityIbge, nfceEnabled, nfceEnv, qrCodeUrl, consultUrl);
    }

    private static async Task<JsonObject> BuildStationViewAsync(
        NpgsqlConnection conn,
        string tenantId,
        NfceStationRow st,
        StationCompanyMeta meta,
        CancellationToken ct)
    {
        var nextCmd = conn.Sql("""
            select greatest(
                (select coalesce(max(number::bigint), 0)
                 from fiscal_document
                 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                   and kind = 'nfce' and environment = $2 and series = $3 and number ~ '^[0-9]+$'),
                (select coalesce(max(number_end), 0)
                 from fiscal_event
                 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                   and kind = 'inutilization' and model = 65 and environment = $2 and series = $4
                   and status in ('pending', 'registered'))
            )
            """);
        var last = (long)(await nextCmd.ExecuteScalarAsync([
            tenantId,
            meta.NfceEnvironment,
            st.Series.ToString(CultureInfo.InvariantCulture),
            st.Series
        ], ct) ?? 0L);

        var ufCode = 0;
        if (meta.CityIbgeCode is { Length: >= 2 } ibge)
            int.TryParse(ibge[..2], NumberStyles.None, CultureInfo.InvariantCulture, out ufCode);

        string? reason = null;
        if (!meta.NfceEnabled)
            reason = "A emissão de NFC-e não está ligada em Configurações › Fiscal.";
        else if (ufCode == 0)
            reason = "Falta o endereço da empresa, com o código IBGE da cidade.";
        else if (string.IsNullOrEmpty(meta.QrCodeUrl))
            reason = "Emita uma NFC-e online neste ambiente primeiro: dela vem o endereço do QR code do estado.";

        return new JsonObject
        {
            ["id"] = st.Id.ToString(),
            ["name"] = st.Name,
            ["series"] = st.Series,
            ["environment"] = meta.NfceEnvironment,
            ["nextNumber"] = last + 1,
            ["cnpj"] = tenantId,
            ["ufCode"] = ufCode,
            ["qrCodeUrl"] = string.IsNullOrEmpty(meta.QrCodeUrl) ? null : meta.QrCodeUrl,
            ["consultUrl"] = string.IsNullOrEmpty(meta.ConsultUrl) ? null : meta.ConsultUrl,
            ["available"] = reason is null,
            ["reason"] = reason,
            ["seenAt"] = FormatInstant(st.SeenAt),
            ["createdAt"] = FormatInstant(st.CreatedAt)
        };
    }
}
