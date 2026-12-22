using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

internal static class TenantLimits
{
    public static async Task RequireStoreAsync(DbWriteTx tx, ITenantContext caller, CancellationToken ct)
    {
        int? limit;
        await using (var plan = tx.CreateCommand("""
            select p.max_stores, s.status from public.subscription s
            join public.plan p on p.id = s.plan_id
            where s.tenant_id = $1 for update of s
            """))
        {
            plan.Parameters.AddWithValue(caller.TenantId);
            await using var reader = await plan.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                throw ProblemException.Conflict("subscription_required", "Assinatura não encontrada.");
            if (reader.GetString(1) is "read_only" or "canceled")
                throw new ProblemException(402, "subscription_read_only", "Pagamento necessário", "Assinatura em modo somente leitura.");
            limit = reader.IsDBNull(0) ? null : reader.GetInt32(0);
        }

        if (limit is null) return;
        await using var stores = tx.CreateCommand("select count(*) from active_store where tenant_id = $1");
        stores.Parameters.AddWithValue(caller.TenantId);
        if (await stores.ExecuteScalarAsync(ct) is long count && count >= limit)
            throw ProblemException.Conflict("plan_limit", "O plano atingiu o limite de lojas.");
    }
}
