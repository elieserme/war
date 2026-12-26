using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> SetCompanyPlanAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        if (!PlatformShared.TryGetGuid(body, "planId", out var planId) || planId is null)
            throw ProblemException.Invalid("planId", "não deve ser nulo");

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var oldPlanId = await LockSubscriptionOrNotFoundAsync(conn, tx, id, tok);

            var oldCodeCmd = conn.Sql("select code from plan where id = $1", tx);
            var oldCode = await oldCodeCmd.ExecuteScalarAsync([oldPlanId], tok) as string ?? string.Empty;

            var newCodeCmd = conn.Sql("select code from plan where id = $1 and active", tx);
            var newCode = await newCodeCmd.ExecuteScalarAsync([planId.Value], tok) as string;
            if (newCode is null)
                throw ProblemException.InvalidReference("planId");

            var upd = conn.Sql("""
                update subscription
                set plan_id = $1, next_plan_id = null, updated_at = $2
                where tenant_id = (select tenant_id from public.company where id = $3 and deleted_at is null)
                """, tx);
            await upd.ExecuteAsync([planId.Value, now, id], tok);

            await PlatformBillingLogic.RepriceOpenInvoicesAndSettleAsync(conn, tx, settings, id, now, tok);

            var data = new JsonObject { ["from"] = oldCode, ["to"] = newCode };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "subscription.plan_changed", "company", id, data, now, tok);
            return true;
        }, ct);

        return await CompanyResultAsync(db, id, ct);
    }
}
