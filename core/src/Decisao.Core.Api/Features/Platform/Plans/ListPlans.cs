using Decisao.Core.Api.Features.Billing;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformEndpoints
{
    private static async Task<IResult> ListAllPlansAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var plans = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                       active, public, is_default, sort_order, (select count(*) from subscription s where s.plan_id = plan.id)
                from plan
                order by sort_order asc, price asc, id
                """);
            var list = new List<BillingPlanResponse>();
            await using var r = await cmd.ExecuteReaderAsync([], cancellationToken: token);
            while (await r.ReadAsync(token))
                list.Add(BillingEndpoints.ReadPlan(r) with { Companies = r.GetInt64(12) });
            return list.ToArray();
        }, ct);

        return Results.Json(plans, AppJsonContext.Default.BillingPlanResponseArray);
    }
}
