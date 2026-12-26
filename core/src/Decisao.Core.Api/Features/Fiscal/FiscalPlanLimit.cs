using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static async Task CheckPlanFiscalLimitAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        {
            var lockCmd = conn.Sql("select 1 from subscription where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null) for update", tx);
            await lockCmd.ExecuteScalarAsync([companyId], ct);
        }

        string? planName = null;
        int? maxDocs = null;
        {
            var planCmd = conn.Sql("""
                select p.name, p.max_fiscal_documents
                from subscription s
                join plan p on p.id = s.plan_id
                where s.tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                """, tx);
            await using var r = await planCmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                planName = r.GetString(0);
                maxDocs = r.IsDBNull(1) ? null : r.GetInt32(1);
            }
        }

        if (!maxDocs.HasValue)
            return;

        var local = now.ToOffset(SaoPauloOffset);
        var monthStart = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, SaoPauloOffset).ToUniversalTime();

        var cntCmd = conn.Sql("""
            select (select count(*) from fiscal_document where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
              and created_at >= $2)
                 + (select count(*) from fiscal_event where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                   and created_at >= $2)
            """, tx);
        var used = (long)(await cntCmd.ExecuteScalarAsync([companyId, monthStart], ct) ?? 0L);

        if (used >= maxDocs.Value)
        {
            var limit = maxDocs.Value;
            throw ProblemException.Conflict("plan_limit",
                $"O plano {planName} permite {(limit == 1 ? "1 nota" : $"{limit} notas")} por mês. Troque de plano em Configurações > Assinatura.");
        }
    }
}
