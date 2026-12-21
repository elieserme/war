using Decisao.Api.Billing;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed record CancelMonthlyOrder(Guid OperationId, Guid CompanyId, DateTimeOffset ExpectedEnd, int Revision = 0);
internal sealed record MonthlyOrder(Guid OperationId, Guid CompanyId, decimal ExpectedPrice, DateTimeOffset? TrialEndsAt, Guid? PreviousOperationId = null);

internal sealed partial class AuthFlow
{
    private const decimal MonthlyPrice = 499m;

    /// <summary>Finds the most recent monthly subscription for the billing scope.</summary>
    private Task<MonthlyContract?> LatestMonthly() => db.Set<MonthlyContract>()
        .OrderByDescending(x => x.ConfirmedAt).FirstOrDefaultAsync(ct);

    /// <summary>Restores renewal before access expires without issuing a second invoice.</summary>
    internal async Task<IResult> RestoreMonthly(CancelMonthlyOrder order)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner || order.CompanyId != membership.CompanyId) return Error(403, "forbidden");
        await TenantBilling.Lock(db, ct);
        if (!await CanManageBilling()) return Error(403, "forbidden");
        var cancellation = await db.Set<MonthlyCancellation>().SingleOrDefaultAsync(x =>
            x.CompanyId == order.CompanyId && x.OperationId == order.OperationId && x.Revision == order.Revision, ct);
        if (cancellation == null) return Error(404, "not_found");
        if (cancellation.EndsAt != order.ExpectedEnd.UtcDateTime) return Error(409, "monthly_terms_changed");
        var prior = await db.Set<MonthlyRestore>().SingleOrDefaultAsync(x =>
            x.OperationId == order.OperationId && x.Revision == order.Revision, ct);
        if (prior == null)
        {
            var now = await MonthlyBilling.Now(db, ct);
            if (now >= cancellation.EndsAt || (await LatestMonthly())?.OperationId != order.OperationId)
                return Error(409, "monthly_terms_changed");
            prior = new MonthlyRestore(membership.TenantId, order.CompanyId, order.OperationId, order.Revision, user.Id, now);
            db.Add(prior);
        }
        return Results.Ok(new { prior.OperationId, prior.Revision, prior.RestoredAt });
    }

    /// <summary>Confirms the current monthly price while preserving remaining trial days.</summary>
    internal async Task<IResult> ConfirmMonthly(MonthlyOrder order)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner || order.CompanyId != membership.CompanyId) return Error(403, "forbidden");
        if (order.OperationId == Guid.Empty) return Error(400, "invalid_operation");
        await TenantBilling.Lock(db, ct);
        if (!await CanManageBilling()) return Error(403, "forbidden");
        if (!await db.Set<Subscription>().AnyAsync(x => x.PlanVersionId == SignupPlan.Essential, ct))
            return Error(404, "not_found");
        var contract = await db.Set<MonthlyContract>().SingleOrDefaultAsync(x => x.OperationId == order.OperationId, ct);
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
            var latest = await LatestMonthly();
            if (latest?.OperationId != order.PreviousOperationId ||
                (latest != null && !await TenantBilling.PendingCancellations(db)
                    .AnyAsync(x => x.OperationId == latest.OperationId && x.EndsAt <= now, ct)))
                return Error(409, "monthly_already_confirmed");
            if (order.ExpectedPrice != MonthlyPrice || order.TrialEndsAt?.UtcDateTime != trialEnd)
                return Error(409, "monthly_terms_changed");
            contract = new MonthlyContract(membership.TenantId, membership.CompanyId, user.Id,
                order.OperationId, now, trialEnd ?? now, MonthlyPrice);
            db.Add(contract);
            MonthlyBilling.Issue(db, contract, 0, now);
        }
        return Results.Ok(new { contract.OperationId, contract.ConfirmedAt, contract.StartsAt, price = SeatMoney(contract.Price) });
    }

    /// <summary>Stops renewal while retaining access through the applicable end date.</summary>
    internal async Task<IResult> CancelMonthly(CancelMonthlyOrder order)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner || order.CompanyId != membership.CompanyId) return Error(403, "forbidden");
        await TenantBilling.Lock(db, ct);
        if (!await CanManageBilling()) return Error(403, "forbidden");
        var contract = await LatestMonthly();
        if (contract == null || contract.CompanyId != membership.CompanyId || contract.OperationId != order.OperationId)
            return Error(404, "not_found");
        var prior = await db.Set<MonthlyCancellation>().SingleOrDefaultAsync(x =>
            x.OperationId == order.OperationId && x.Revision == order.Revision, ct);
        if (prior == null && order.Revision != await db.Set<MonthlyRestore>().CountAsync(x => x.OperationId == order.OperationId, ct))
            return Error(409, "monthly_terms_changed");
        var now = await MonthlyBilling.Now(db, ct);
        var end = prior?.EndsAt ?? MonthlyBilling.AccessEnd(contract.StartsAt, now);
        if (end != order.ExpectedEnd.UtcDateTime) return Error(409, "monthly_terms_changed");
        if (prior == null)
        {
            prior = new MonthlyCancellation(contract.TenantId, contract.CompanyId, contract.OperationId, order.Revision, user.Id, now, end);
            db.Add(prior);
        }
        return Results.Ok(new { prior.CancelledAt, prior.EndsAt });
    }

    /// <summary>Routes plan changes through the payer's subscription state.</summary>
    internal async Task<IResult> SubscriptionPlan(bool start)
    {
        requestContext.Response.Headers.CacheControl = "no-store";
        if (!Owner) return Error(403, "forbidden");
        if (start) await TenantBilling.Lock(db, ct);
        var subscription = await db.Set<Subscription>().SingleOrDefaultAsync(ct);
        if (subscription?.PlanVersionId != SignupPlan.Essential) return Error(404, "not_found");
        var contract = await LatestMonthly();
        if (start && contract != null) return Error(409, "monthly_already_confirmed");
        var trial = await db.Set<BusinessTrial>().SingleOrDefaultAsync(ct);
        var now = await db.Database.SqlQuery<DateTime>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);
        if (start && trial == null)
        {
            trial = new BusinessTrial(membership.TenantId, user.Id, now, now.AddDays(SignupPlan.TrialDays));
            db.Add(trial);
        }
        var active = trial != null && trial.StartedAt <= now && now < trial.EndsAt;
        var access = await BillingState();
        var canManage = await CanManageBilling();
        // The tenant-wide timestamp never grants access to another company's invoice.
        var outstanding = canManage && access.DueAt.HasValue
            ? await (from period in db.Set<MonthlyPeriod>()
                     join invoice in db.Set<BillingInvoice>() on period.InvoiceId equals invoice.Id
                     where period.StartsAt == access.DueAt.Value &&
                         !db.Set<ApprovedPayment>().Any(x => x.InvoiceId == period.InvoiceId)
                     select new { period.InvoiceId, invoice.Total }).SingleOrDefaultAsync(ct)
            : null;
        var latest = contract?.CompanyId == membership.CompanyId && canManage
            ? await (from period in db.Set<MonthlyPeriod>()
                     join invoice in db.Set<BillingInvoice>() on period.InvoiceId equals invoice.Id
                     join payment in db.Set<ApprovedPayment>() on period.InvoiceId equals payment.InvoiceId into payments
                     from payment in payments.DefaultIfEmpty()
                     orderby period.StartsAt descending
                     select new {
                         period.InvoiceId, period.StartsAt, period.EndsAt, invoice.Total,
                         PaidAt = (DateTime?)payment.ApprovedAt,
                         Refunded = db.Set<RefundCredit>().Where(x => x.ApprovedPaymentId == payment.Id)
                             .Max(x => (decimal?)x.CumulativeAmount)
                     }).FirstOrDefaultAsync(ct)
            : null;
        var cancellation = contract == null ? null : await TenantBilling.PendingCancellations(db)
            .SingleOrDefaultAsync(x => x.OperationId == contract.OperationId, ct);
        var ended = cancellation != null && cancellation.EndsAt <= now;
        var payer = canManage && contract?.CompanyId == membership.CompanyId;
        var revision = payer ? await db.Set<MonthlyRestore>().CountAsync(x => x.OperationId == contract!.OperationId, ct) : 0;
        var business = active || (contract?.StartsAt <= now && (cancellation == null || now < cancellation.EndsAt));
        var subjects = db.Set<SeatClaim>().Where(x => x.ExpiresAt == null || x.ExpiresAt > now);
        var activeUsers = await subjects.Where(x => !x.Invitation).Select(x => x.SubjectKey).Distinct().CountAsync(ct);
        var occupied = await subjects.Select(x => x.SubjectKey).Distinct().CountAsync(ct)
            + await db.Set<SeatReservation>().CountAsync(x => x.ExpiresAt > now, ct);
        var stores = await db.Database.SqlQuery<long>($"SELECT saas.tenant_store_count() AS \"Value\"").SingleAsync(ct);
        return Results.Ok(new {
            usage = new { activeUsers, reservedSeats = occupied - activeUsers, stores },
            previousOperationId = canManage && ended ? (Guid?)contract!.OperationId : null,
            access,
            restoreOffer = !access.Blocked && payer && cancellation != null && !ended
                ? new { cancellation.OperationId, cancellation.CompanyId, cancellation.Revision, expectedEnd = cancellation.EndsAt }
                : null,
            cancelledAt = cancellation?.CancelledAt, accessEndsAt = cancellation?.EndsAt,
            cancellationOffer = contract != null && contract.CompanyId == membership.CompanyId && canManage && cancellation == null
                ? new { contract.OperationId, contract.CompanyId, revision, expectedEnd = MonthlyBilling.AccessEnd(contract.StartsAt, now) }
                : null,
            outstandingInvoice = outstanding == null ? null : new {
                outstanding.InvoiceId, total = SeatMoney(outstanding.Total), access.DueAt
            },
            latestInvoice = latest == null ? null : new {
                latest.InvoiceId, latest.StartsAt, latest.EndsAt, total = SeatMoney(latest.Total),
                latest.PaidAt, refunded = SeatMoney(latest.Refunded ?? 0m)
            },
            payerId = canManage && (contract == null || ended || contract.CompanyId == membership.CompanyId)
                ? membership.CompanyId : (Guid?)null,
            monthlyPrice = SeatMoney(ended ? MonthlyPrice : contract?.Price ?? MonthlyPrice), monthlyStartsAt = ended ? null : contract?.StartsAt,
            canSubscribe = !access.Blocked && (contract == null || ended) && canManage,
            plan = business ? "empresarial" : "essencial",
            maxUsers = business ? SignupPlan.BusinessUsers : subscription.UserLimit,
            maxStores = business ? (int?)null : 1,
            trialDays = SignupPlan.TrialDays,
            trialStatus = contract != null && !active ? "unavailable" : trial == null ? "available" : active ? "active" : "expired",
            trialStartedAt = trial?.StartedAt, trialEndsAt = trial?.EndsAt
        });
    }
}
