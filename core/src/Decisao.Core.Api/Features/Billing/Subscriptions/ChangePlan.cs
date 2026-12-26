using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task<IResult> ChangeSubscriptionPlanAsync(
        HttpContext ctx,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var planIdStr = GetString(body, "planId")?.Trim();
        if (string.IsNullOrEmpty(planIdStr) || !Guid.TryParse(planIdStr, out var targetPlanId))
            throw ProblemException.Invalid("planId", "não deve ser nulo");

        caller.Require("billing.manage");

        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;

            var sub = await LoadSubscriptionLockedAsync(conn, tx, caller.CompanyId, token)
                ?? throw ProblemException.NotFound("Assinatura");

            if (sub.Status == "canceled")
                throw ProblemException.Conflict("subscription_canceled", "A assinatura foi cancelada. Fale com o suporte.");

            var currentPlan = await LoadPlanByIdAsync(conn, tx, sub.PlanId, token)
                ?? throw ProblemException.NotFound("Plano");

            var targetPlan = await LoadActivePublicPlanByIdAsync(conn, tx, targetPlanId, token)
                ?? throw ProblemException.InvalidReference("planId");

            var (users, stores) = await LoadUsageCountsAsync(conn, tx, caller.CompanyId, now, token);

            Guid newPlanId = sub.PlanId;
            Guid? newNextPlanId = sub.NextPlanId;

            if (targetPlan.Id == currentPlan.Id)
            {
                newNextPlanId = null;
            }
            else if (sub.Status == "trialing" || targetPlan.Price >= currentPlan.Price)
            {
                EnsureUsageFitsPlan(targetPlan, users, stores);
                newPlanId = targetPlan.Id;
                newNextPlanId = null;
            }
            else
            {
                EnsureUsageFitsPlan(targetPlan, users, stores);
                newNextPlanId = targetPlan.Id;
            }

            {
                var updCmd = conn.Sql("""
                    update subscription
                    set plan_id = $1, next_plan_id = $2, updated_at = $3
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $4 and deleted_at is null)
                      and company_id = $4
                    """, tx);
                await updCmd.ExecuteAsync([
                    newPlanId,
                    newNextPlanId.HasValue ? (object)newNextPlanId.Value : DBNull.Value,
                    now,
                    caller.CompanyId
                ], token);
            }

            var updatedSub = sub with { PlanId = newPlanId, NextPlanId = newNextPlanId, UpdatedAt = now };
            var effectivePlan = newNextPlanId.HasValue
                ? (await LoadPlanByIdAsync(conn, tx, newNextPlanId.Value, token) ?? targetPlan)
                : (newPlanId == targetPlan.Id ? targetPlan : currentPlan);

            await RepriceOpenInvoicesAsync(conn, tx, settings, updatedSub, effectivePlan, now, token);
            return true;
        }, ct);

        var subView = await db.ReadGlobalAsync(async (conn, token) =>
            await BuildSubscriptionViewAsync(conn, caller.CompanyId, DateTimeOffset.UtcNow, token), ct);

        return Results.Json(subView, AppJsonContext.Default.JsonObject);
    }

    private static void EnsureUsageFitsPlan(PlanRow plan, long users, long stores)
    {
        if (plan.MaxUsers is { } maxUsers && users > maxUsers)
        {
            var unit = maxUsers == 1 ? "1 usuário" : $"{maxUsers} usuários";
            throw ProblemException.Conflict("plan_limit",
                $"O plano {plan.Name} permite até {unit}, e a empresa tem {users} (com os convites pendentes). Troque de plano em Configurações > Assinatura.");
        }
        if (plan.MaxStores is { } maxStores && stores > maxStores)
        {
            var unit = maxStores == 1 ? "1 loja" : $"{maxStores} lojas";
            throw ProblemException.Conflict("plan_limit",
                $"O plano {plan.Name} permite até {unit}, e a empresa tem {stores}. Troque de plano em Configurações > Assinatura.");
        }
    }

    private static async Task<(long Users, long Stores)> LoadUsageCountsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select public.core_used_seats(public.core_tenant($1), $2),
                (select count(*) from active_store where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null))
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([companyId, now], cancellationToken: ct);
        await r.ReadAsync(ct);
        return (r.GetInt64(0), r.GetInt64(1));
    }
}
