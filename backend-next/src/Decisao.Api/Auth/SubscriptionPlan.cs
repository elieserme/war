using Decisao.Api.Billing;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed record CancelMonthlyOrder(Guid OperationId, Guid CompanyId, DateTimeOffset ExpectedEnd);
internal sealed record MonthlyOrder(Guid OperationId, Guid CompanyId, decimal ExpectedPrice, DateTimeOffset? TrialEndsAt);

internal sealed partial class AuthFlow
{
    private const decimal MonthlyPrice = 499m;

    internal async Task<IResult> ConfirmMonthly(MonthlyOrder order)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner || order.CompanyId != membership.CompanyId) return Error(403, "forbidden");
        if (order.OperationId == Guid.Empty) return Error(400, "invalid_operation");
        await TenantBilling.Lock(db, ct);
        if (!await CanManageBilling()) return Error(403, "forbidden");
        if (!await db.Set<Subscription>().AnyAsync(x => x.PlanVersionId == SignupPlan.Essential, ct))
            return Error(404, "not_found");
        var contract = await db.Set<MonthlyContract>().SingleOrDefaultAsync(ct);
        var now = await MonthlyBilling.Now(db, ct);
        var trialEnd = await db.Set<BusinessTrial>().Where(x => x.StartedAt <= now && now < x.EndsAt)
            .Select(x => (DateTime?)x.EndsAt).SingleOrDefaultAsync(ct);
        if (contract != null)
        {
            if (contract.CompanyId != order.CompanyId || contract.RequestedBy != user.Id ||
                contract.OperationId != order.OperationId || order.ExpectedPrice != contract.Price ||
                order.TrialEndsAt?.UtcDateTime != (contract.StartsAt > contract.ConfirmedAt ? contract.StartsAt : (DateTime?)null))
                return Error(409, "monthly_already_confirmed");
        }
        else
        {
            if (order.ExpectedPrice != MonthlyPrice || order.TrialEndsAt?.UtcDateTime != trialEnd)
                return Error(409, "monthly_terms_changed");
            contract = new MonthlyContract(membership.TenantId, membership.CompanyId, user.Id,
                order.OperationId, now, trialEnd ?? now, MonthlyPrice);
            db.Add(contract);
            MonthlyBilling.Issue(db, contract, 0, now);
        }
        return Results.Ok(new { contract.OperationId, contract.ConfirmedAt, contract.StartsAt, price = SeatMoney(contract.Price) });
    }

    internal async Task<IResult> CancelMonthly(CancelMonthlyOrder order)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner || order.CompanyId != membership.CompanyId) return Error(403, "forbidden");
        await TenantBilling.Lock(db, ct);
        if (!await CanManageBilling()) return Error(403, "forbidden");
        var contract = await db.Set<MonthlyContract>().SingleOrDefaultAsync(ct);
        if (contract == null || contract.CompanyId != membership.CompanyId || contract.OperationId != order.OperationId)
            return Error(404, "not_found");
        var prior = await db.Set<MonthlyCancellation>().SingleOrDefaultAsync(ct);
        var now = await MonthlyBilling.Now(db, ct);
        var end = prior?.EndsAt ?? MonthlyBilling.AccessEnd(contract.StartsAt, now);
        if (end != order.ExpectedEnd.UtcDateTime) return Error(409, "monthly_terms_changed");
        if (prior == null)
        {
            prior = new MonthlyCancellation(contract.TenantId, contract.CompanyId, user.Id, now, end);
            db.Add(prior);
        }
        return Results.Ok(new { prior.CancelledAt, prior.EndsAt });
    }

    internal async Task<IResult> SubscriptionPlan(bool start)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner) return Error(403, "forbidden");
        if (start) await TenantBilling.Lock(db, ct);
        var subscription = await db.Set<Subscription>().SingleOrDefaultAsync(ct);
        if (subscription?.PlanVersionId != SignupPlan.Essential) return Error(404, "not_found");
        var contract = await db.Set<MonthlyContract>().SingleOrDefaultAsync(ct);
        if (start && contract != null) return Error(409, "monthly_already_confirmed");
        var trial = await db.Set<BusinessTrial>().SingleOrDefaultAsync(ct);
        var now = await db.Database.SqlQuery<DateTime>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);
        if (start && trial == null)
        {
            trial = new BusinessTrial(membership.TenantId, user.Id, now, now.AddDays(SignupPlan.TrialDays));
            db.Add(trial);
        }
        var active = trial != null && trial.StartedAt <= now && now < trial.EndsAt;
        var canManage = await CanManageBilling();
        var latest = contract?.CompanyId == membership.CompanyId && canManage
            ? await (from period in db.Set<MonthlyPeriod>()
                     join invoice in db.Set<BillingInvoice>() on period.InvoiceId equals invoice.Id
                     join payment in db.Set<ApprovedPayment>() on period.InvoiceId equals payment.InvoiceId into payments
                     from payment in payments.DefaultIfEmpty()
                     orderby period.Number descending
                     select new {
                         period.InvoiceId, period.StartsAt, period.EndsAt, invoice.Total,
                         PaidAt = (DateTime?)payment.ApprovedAt,
                         Refunded = db.Set<RefundCredit>().Where(x => x.ApprovedPaymentId == payment.Id)
                             .Max(x => (decimal?)x.CumulativeAmount)
                     }).FirstOrDefaultAsync(ct)
            : null;
        var cancellation = await db.Set<MonthlyCancellation>().SingleOrDefaultAsync(ct);
        var business = active || (contract?.StartsAt <= now && (cancellation == null || now < cancellation.EndsAt));
        var subjects = db.Set<SeatClaim>().Where(x => x.ExpiresAt == null || x.ExpiresAt > now);
        var activeUsers = await subjects.Where(x => !x.Invitation).Select(x => x.SubjectKey).Distinct().CountAsync(ct);
        var occupied = await subjects.Select(x => x.SubjectKey).Distinct().CountAsync(ct)
            + await db.Set<SeatReservation>().CountAsync(x => x.ExpiresAt > now, ct);
        var stores = await db.Database.SqlQuery<long>($"SELECT saas.tenant_store_count() AS \"Value\"").SingleAsync(ct);
        return Results.Ok(new {
            usage = new { activeUsers, reservedSeats = occupied - activeUsers, stores },
            cancelledAt = cancellation?.CancelledAt, accessEndsAt = cancellation?.EndsAt,
            cancellationOffer = contract != null && contract.CompanyId == membership.CompanyId && canManage && cancellation == null
                ? new { contract.OperationId, contract.CompanyId, expectedEnd = MonthlyBilling.AccessEnd(contract.StartsAt, now) }
                : null,
            latestInvoice = latest == null ? null : new {
                latest.InvoiceId, latest.StartsAt, latest.EndsAt, total = SeatMoney(latest.Total),
                latest.PaidAt, refunded = SeatMoney(latest.Refunded ?? 0m)
            },
            payerId = canManage && (contract == null || contract.CompanyId == membership.CompanyId)
                ? membership.CompanyId : (Guid?)null,
            monthlyPrice = SeatMoney(contract?.Price ?? MonthlyPrice), monthlyStartsAt = contract?.StartsAt,
            canSubscribe = contract == null && canManage,
            plan = business ? "empresarial" : "essencial",
            maxUsers = business ? SignupPlan.BusinessUsers : subscription.UserLimit,
            maxStores = business ? (int?)null : 1,
            trialDays = SignupPlan.TrialDays,
            trialStatus = contract != null && !active ? "unavailable" : trial == null ? "available" : active ? "active" : "expired",
            trialStartedAt = trial?.StartedAt, trialEndsAt = trial?.EndsAt
        });
    }
}
