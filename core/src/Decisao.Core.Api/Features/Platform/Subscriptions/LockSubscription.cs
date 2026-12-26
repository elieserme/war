using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    // Credits, discounts and plan changes must serialize against the same tenant subscription.
    private static async Task<Guid> LockSubscriptionOrNotFoundAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string companyId,
        CancellationToken ct)
    {
        var cmd = conn.Sql("select plan_id from subscription where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null) for update", tx);
        var result = await cmd.ExecuteScalarAsync([companyId], ct);
        if (result is not Guid planId)
            throw ProblemException.NotFound("Assinatura da empresa não encontrada.");
        return planId;
    }
}
