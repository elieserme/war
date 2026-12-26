using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task<FiscalEventRow> InutilizeNumbersAsync(
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CallerContext caller,
        string kind,
        string? environmentOverride,
        short? seriesOverride,
        int start,
        int end,
        string reason,
        CancellationToken ct)
    {
        var isNfce = kind == "nfce";
        var model = isNfce ? ModelNfce : ModelNfe;
        var noun = isNfce ? "NFC-e" : "NF-e";

        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);

        var eventId = Guid.CreateVersion7();
        string environment;
        short series;
        short fullYear;
        string state;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            await tx.Sql("""
                insert into fiscal_settings (company_uuid, created_at, created_by, updated_at, updated_by)
                values (public.core_company($1), $2, $3, $2, $3)
                on conflict (company_uuid) do nothing
                """).ExecuteAsync([caller.CompanyId, tx.Now, caller.UserId], ct);

            bool enabled;
            string configuredEnv;
            short configuredSeries;
            int nextHom;
            int nextProd;

            {
                var fsCmd = tx.Sql("""
                    select c.state,
                           fs.nfe_enabled, fs.nfe_environment, fs.nfe_series, fs.nfe_next_number_homologacao, fs.nfe_next_number_producao,
                           fs.nfce_enabled, fs.nfce_environment, fs.nfce_series, fs.nfce_next_number_homologacao, fs.nfce_next_number_producao
                    from fiscal_settings fs
                    join company c on c.company_uuid = fs.company_uuid
                    where fs.tenant_id = $1 and fs.company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                    for update of fs
                    """);
                await using var r = await fsCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid], cancellationToken: ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound("Empresa");

                state = r.IsDBNull(0) ? "SP" : r.GetString(0);
                if (isNfce)
                {
                    enabled = r.GetBoolean(6);
                    configuredEnv = r.GetString(7);
                    configuredSeries = r.GetInt16(8);
                    nextHom = r.GetInt32(9);
                    nextProd = r.GetInt32(10);
                }
                else
                {
                    enabled = r.GetBoolean(1);
                    configuredEnv = r.GetString(2);
                    configuredSeries = r.GetInt16(3);
                    nextHom = r.GetInt32(4);
                    nextProd = r.GetInt32(5);
                }
            }

            if (!enabled)
            {
                throw new ProblemException(422, "fiscal_not_ready", "Emissão fiscal incompleta",
                    $"A emissão de {noun} não está ligada em Configurações › Fiscal.");
            }

            environment = environmentOverride ?? configuredEnv;
            series = seriesOverride ?? configuredSeries;
            if (isNfce && environment == "homologacao")
            {
                await FiscalSeries.LockStationsAsync(tx, caller, ct);
                await FiscalSeries.RequireCentralAsync(tx, caller, series, ct);
            }

            if (series == configuredSeries)
            {
                var next = environment == "producao" ? nextProd : nextHom;
                if (end >= next)
                {
                    throw ProblemException.Invalid("end", "Só números que a numeração já passou: "
                        + (next > 1 ? $"o último é o {next - 1}" : "nenhum número foi usado ainda") + ".");
                }
            }

            var seriesText = series.ToString(CultureInfo.InvariantCulture);
            {
                var usedCmd = tx.Sql("""
                    select min(number::int)
                    from fiscal_document
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and kind = $3 and environment = $4 and series = $5
                      and number ~ '^[0-9]+$' and number::int between $6 and $7
                      and status in ('pending', 'authorized', 'cancelling', 'cancelled', 'denied')
                    """);
                var usedObj = await usedCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, kind, environment, seriesText, start, end], ct);
                if (usedObj is int taken)
                    throw ProblemException.Invalid("start", $"O número {taken} já é de uma {noun}.");
            }

            {
                var dupCmd = tx.Sql("""
                    select exists (
                        select 1 from fiscal_event
                        where tenant_id = $1 and company_uuid = $2
                          and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                          and kind = 'inutilization' and model = $3 and environment = $4
                          and series = $5 and status in ('pending', 'registered')
                          and number_start <= $7 and number_end >= $6
                    )
                    """);
                if ((bool)(await dupCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, model, environment, series, start, end], ct) ?? false))
                    throw ProblemException.Invalid("start", "Parte desses números já foi inutilizada.");
            }

            await CheckPlanFiscalLimitAsync(tx.Connection, tx.Transaction, caller.CompanyId, tx.Now, ct);
            fullYear = (short)tx.Now.ToOffset(SaoPauloOffset).Year;

            await tx.Sql("""
                insert into fiscal_event (
                    company_uuid, id, kind, environment, model, series, number_start, number_end, year,
                    text, status, messages, next_check_at, created_at, created_by, updated_at, updated_by)
                values (public.core_company($1), $2, 'inutilization', $3, $4, $5, $6, $7, $8, $9, 'pending', '[]'::jsonb, $10, $10, $11, $10, $11)
                """).ExecuteAsync([
                caller.CompanyId,
                eventId,
                environment,
                model,
                series,
                start,
                end,
                fullYear,
                reason,
                tx.Now,
                caller.UserId
            ], ct);
            await tx.CommitAsync(ct);
        }

        var yearTwo = fullYear % 100;
        var workerResp = await worker.InutilizarAsync(new WorkerInutilizarNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(state),
            Model: model,
            Production: environment == "producao",
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            EmitterCnpj: caller.CompanyId,
            YearTwoDigits: yearTwo,
            Series: series,
            NumberStart: start,
            NumberEnd: end,
            Justification: reason), ct);

        var (finalStatus, messages) = EventOutcome(workerResp);
        var xmlPath = await StoreEventXmlAsync(storage, caller.CompanyId, eventId, workerResp.RawReturnXml, ct);
        await SaveEventStateAsync(db, caller, eventId, finalStatus, workerResp.Protocol, messages, xmlPath, null, ct);

        if (!workerResp.Approved)
        {
            var codeStr = workerResp.StatusCode.ToString(CultureInfo.InvariantCulture);
            throw new ProblemException(422, "fiscal_rejected", "Inutilização recusada",
                $"A SEFAZ recusou a inutilização. {codeStr} {workerResp.Reason}".Trim());
        }

        return await LoadEventRowAsync(db, caller.CompanyId, eventId, ct);
    }
}
