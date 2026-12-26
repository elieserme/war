using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private const int MaxStationSeries = 889;

    private static async Task<IResult> PutNfceStationAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var name = (GetString(body, "name") ?? string.Empty).Trim();
        var errors = new ValidationErrors();
        if (name.Length == 0)
            errors.Add("name", "não deve estar em branco");
        if (RuneLength(name) > 100)
            errors.Add("name", "tamanho deve ser entre 0 e 100");
        errors.ThrowIfAny();

        bool created;
        NfceStationRow station;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            NfceStationRow? existing = null;
            {
                var findCmd = tx.Sql("""
                    select id, name, series, seen_at, created_at
                    from nfce_station
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and id = $3
                    for update
                    """);
                await using var r = await findCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: ct);
                if (await r.ReadAsync(ct))
                {
                    existing = new NfceStationRow(
                        r.GetGuid(0),
                        r.GetString(1),
                        r.GetInt16(2),
                        r.GetFieldValue<DateTimeOffset>(3),
                        r.GetFieldValue<DateTimeOffset>(4));
                }
            }

            created = existing is null;
            if (existing is null)
            {
                await FiscalSeries.LockStationsAsync(tx, caller, ct);

                short apiSeries = 1;
                {
                    var fsCmd = tx.Sql("select coalesce(nfce_series, 1::smallint) from fiscal_settings where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)");
                    var sObj = await fsCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid], ct);
                    if (sObj is not null and not DBNull)
                        apiSeries = Convert.ToInt16(sObj, CultureInfo.InvariantCulture);
                }

                short? freeSeries = null;
                {
                    var freeCmd = tx.Sql("""
                        select n::smallint
                        from generate_series(1, $1) n
                        where n <> $2
                          and not exists (select 1 from fiscal_series f where (f.tenant_id, f.company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
                            and f.cnpj = $3 and f.model = 65 and f.series = n)
                          and not exists (select 1 from nfce_station t where (t.tenant_id, t.company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
                            and t.series = n)
                          and not exists (select 1 from fiscal_document d where (d.tenant_id, d.company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
                            and d.kind = 'nfce' and d.series = n::text)
                        order by n
                        limit 1
                        """);
                    var fObj = await freeCmd.ExecuteScalarAsync([MaxStationSeries, (int)apiSeries, caller.CompanyId], ct);
                    if (fObj is short fVal) freeSeries = fVal;
                }

                if (!freeSeries.HasValue)
                {
                    throw new ProblemException(422, "fiscal_station_series", "Sem série livre",
                        "Todas as séries da NFC-e estão em uso.");
                }

                await tx.Sql("""
                    insert into nfce_station (company_uuid, id, name, series, seen_at, created_at, created_by)
                    values (public.core_company($1), $2, $3, $4, $5, $5, $6)
                    """).ExecuteAsync([caller.CompanyId, id, name, freeSeries.Value, tx.Now, caller.UserId], ct);

                station = new NfceStationRow(id, name, freeSeries.Value, tx.Now, tx.Now);
            }
            else
            {
                await tx.Sql("""
                    update nfce_station
                    set name = $1, seen_at = $2
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
                      and id = $4
                    """).ExecuteAsync([name, tx.Now, caller.CompanyId, id], ct);

                station = existing with { Name = name, SeenAt = tx.Now };
            }

            await tx.CommitAsync(ct);
        }

        var view = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var meta = await LoadStationCompanyMetaAsync(conn, caller.CompanyId, token);
            return await BuildStationViewAsync(conn, caller.CompanyId, station, meta, token);
        }, ct);

        if (created)
        {
            ctx.Response.Headers.Location = OriginBase(ctx.Request) + $"/v1/fiscal/nfce-stations/{id}";
            return Results.Json(view, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
        }

        return Results.Json(view, AppJsonContext.Default.JsonObject);
    }
}
