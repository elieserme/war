using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed partial class AuthFlow
{
    internal async Task<IResult> SubscriptionPlan(bool start)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner) return Error(403, "forbidden");
        if (start) await TenantBilling.Lock(db, ct);
        var subscription = await db.Set<Subscription>().SingleOrDefaultAsync(ct);
        if (subscription?.PlanVersionId != SignupPlan.Essential) return Error(404, "not_found");
        var trial = await db.Set<BusinessTrial>().SingleOrDefaultAsync(ct);
        var now = await db.Database.SqlQuery<DateTime>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);
        if (start && trial == null)
        {
            trial = new BusinessTrial(membership.TenantId, user.Id, now, now.AddDays(SignupPlan.TrialDays));
            db.Add(trial);
        }
        var active = trial != null && trial.StartedAt <= now && now < trial.EndsAt;
        var subjects = db.Set<SeatClaim>().Where(x => x.ExpiresAt == null || x.ExpiresAt > now);
        var activeUsers = await subjects.Where(x => !x.Invitation).Select(x => x.SubjectKey).Distinct().CountAsync(ct);
        var occupied = await subjects.Select(x => x.SubjectKey).Distinct().CountAsync(ct)
            + await db.Set<SeatReservation>().CountAsync(x => x.ExpiresAt > now, ct);
        var stores = await db.Database.SqlQuery<long>($"SELECT saas.tenant_store_count() AS \"Value\"").SingleAsync(ct);
        return Results.Ok(new {
            usage = new { activeUsers, reservedSeats = occupied - activeUsers, stores },
            plan = active ? "empresarial" : "essencial",
            maxUsers = active ? SignupPlan.BusinessUsers : subscription.UserLimit,
            maxStores = active ? (int?)null : 1,
            trialDays = SignupPlan.TrialDays,
            trialStatus = trial == null ? "available" : active ? "active" : "expired",
            trialStartedAt = trial?.StartedAt, trialEndsAt = trial?.EndsAt
        });
    }
}
