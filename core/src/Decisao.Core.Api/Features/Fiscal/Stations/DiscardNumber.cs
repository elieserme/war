using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<IResult> DiscardNfceNumberAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var errors = new ValidationErrors();
        var environment = (GetString(body, "environment") ?? string.Empty).Trim();
        if (environment is not ("homologacao" or "producao"))
            errors.Add("environment", "Use homologacao ou producao.");

        var numberLong = GetLong(body, "number");
        if (numberLong is not (>= 1 and <= 999_999_999))
            errors.Add("number", "O número vai de 1 a 999999999.");
        errors.ThrowIfAny();

        var number = (int)numberLong!.Value;

        var (station, alreadyUsed, existingEvent) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            NfceStationRow? st = null;
            {
                var stCmd = conn.Sql("""
                    select id, name, series, seen_at, created_at
                    from nfce_station
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and id = $3
                    """);
                await using var r = await stCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: token);
                if (await r.ReadAsync(token))
                {
                    st = new NfceStationRow(r.GetGuid(0), r.GetString(1), r.GetInt16(2),
                        r.GetFieldValue<DateTimeOffset>(3), r.GetFieldValue<DateTimeOffset>(4));
                }
            }

            if (st is null)
                throw ProblemException.NotFound("Estação NFC-e");

            var seriesText = st.Series.ToString(CultureInfo.InvariantCulture);
            var numText = number.ToString(CultureInfo.InvariantCulture);

            var usedCmd = conn.Sql("""
                select exists (
                    select 1 from fiscal_document
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and kind = 'nfce' and environment = $3 and series = $4 and number = $5
                )
                """);
            var used = (bool)(await usedCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, environment, seriesText, numText], token) ?? false);

            FiscalEventRow? kept = null;
            if (!used)
            {
                var evCmd = conn.Sql("""
                    select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                           year, text, status, protocol, messages::text, xml_path, pdf_path, created_at
                    from fiscal_event
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and kind = 'inutilization' and model = 65 and environment = $3
                      and series = $4 and status in ('pending', 'registered')
                      and number_start <= $5 and number_end >= $5
                    order by created_at asc
                    limit 1
                    """);
                await using var er = await evCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, environment, st.Series, number], cancellationToken: token);
                if (await er.ReadAsync(token))
                    kept = ReadEventRow(er);
            }

            return (st, used, kept);
        }, ct);

        if (alreadyUsed)
        {
            throw ProblemException.Conflict("fiscal_number_used",
                $"O número {number} da série {station.Series} já é de uma NFC-e: não é inutilizado.");
        }

        if (existingEvent is not null)
            return Results.Json(BuildEventView(existingEvent), AppJsonContext.Default.JsonObject);

        var reason = $"NFC-e descartada no PDV {station.Name} sem enviar a venda";
        if (reason.Length > 255)
            reason = reason[..255];

        var ev = await InutilizeNumbersAsync(
            db, sealer, storage, worker, caller,
            kind: "nfce",
            environmentOverride: environment,
            seriesOverride: station.Series,
            start: number,
            end: number,
            reason: reason,
            ct: ct);

        ctx.Response.Headers.Location = OriginBase(ctx.Request) + $"/v1/fiscal-events/{ev.Id}";
        return Results.Json(BuildEventView(ev), AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
    }
}
