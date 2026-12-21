using System.Text.Json;
using Decisao.Domain;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

internal sealed record MonthlyContract(Guid TenantId, Guid CompanyId, Guid RequestedBy, Guid OperationId,
    DateTime ConfirmedAt, DateTime StartsAt, decimal Price) : ITenantRow;
internal sealed record MonthlyRestore(Guid TenantId, Guid CompanyId, Guid OperationId, int Revision, Guid RequestedBy,
    DateTime RestoredAt) : ITenantRow;
internal sealed record MonthlyCancellation(Guid TenantId, Guid CompanyId, Guid OperationId, int Revision, Guid RequestedBy,
    DateTime CancelledAt, DateTime EndsAt) : ITenantRow;
internal sealed record MonthlyPeriod(Guid TenantId, Guid CompanyId, Guid OperationId, int Number, DateTime StartsAt,
    DateTime EndsAt, Guid InvoiceId) : ICompanyRow;

internal static class SignupPlan
{
    internal static readonly Guid Essential = Guid.Parse("019d7d26-dce5-7662-8ef6-d602096940a1");
    internal const int Users = 2;
    internal const int BusinessUsers = 10;
    internal const int TrialDays = 14;
}

internal sealed record BusinessTrial(Guid TenantId, Guid RequestedBy, DateTime StartedAt, DateTime EndsAt) : ITenantRow;

// Immutable subscription terms for the first cycle. Never populated from a client request.
internal sealed record Subscription(Guid TenantId, Guid PlanVersionId, int UserLimit) : ITenantRow;
internal sealed record SeatReservation(Guid TenantId, Guid SubjectId, DateTime ExpiresAt) : ITenantRow;
// Read-only projection of audited memberships and invitations. No raw email addresses.
internal sealed record SeatClaim(Guid TenantId, Guid CompanyId, bool Invitation, Guid SourceId,
    string SubjectKey, DateTime? ExpiresAt) : ICompanyRow;
internal sealed record BillingInvoice(Guid TenantId, Guid CompanyId, Guid Id, decimal Total) : ICompanyRow;
internal sealed record ApprovedPayment(Guid TenantId, Guid CompanyId, Guid InvoiceId,
    Guid Id, string EventId, string PaymentId, decimal Amount, DateTime ApprovedAt) : ICompanyRow;

internal sealed record PaymentRefund(Guid TenantId, Guid CompanyId, Guid ApprovedPaymentId,
    string EventId, DateTime RefundedAt) : ICompanyRow;

internal sealed record RefundCredit(Guid TenantId, Guid CompanyId, Guid ApprovedPaymentId,
    decimal CumulativeAmount, decimal Amount, string EventId, DateTime RecordedAt) : ICompanyRow;

internal sealed record RefundNotice(Guid TenantId, Guid CompanyId, Guid InvoiceId, string PaymentId,
    decimal CumulativeAmount, string EventId, DateTime ReceivedAt) : ICompanyRow;

internal sealed record RefundDismissal(Guid TenantId, Guid CompanyId, Guid InvoiceId, string PaymentId,
    decimal CumulativeAmount, Guid AdministratorId, string Reason, DateTime DismissedAt) : ICompanyRow;

internal static class BillingModel
{
    /// <summary>Maps tenant subscriptions, capacity, invoices and payment evidence.</summary>
    internal static void Configure(ModelBuilder model)
    {
        var plan = model.Entity<Subscription>();
        plan.ToTable("subscription", "saas", t => t.HasCheckConstraint("ck_subscription_users", "user_limit > 0"));
        plan.HasKey(x => x.TenantId);
        plan.HasOne<Tenant>().WithOne().HasForeignKey<Subscription>(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);

        var trial = model.Entity<BusinessTrial>();
        trial.ToTable("business_trial", "saas", t => t.HasCheckConstraint("ck_trial_duration",
            "ends_at = started_at + interval '336 hours'"));
        trial.HasKey(x => x.TenantId);
        trial.HasOne<Subscription>().WithOne().HasForeignKey<BusinessTrial>(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        foreach (var property in trial.Metadata.GetProperties())
            property.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));

        var contract = model.Entity<MonthlyContract>();
        contract.ToTable("monthly_contract", "saas", t => t.HasCheckConstraint("ck_monthly_terms",
            "price = 499 AND starts_at >= confirmed_at"));
        contract.HasKey(x => new { x.TenantId, x.OperationId });
        contract.HasIndex(x => new { x.TenantId, x.ConfirmedAt }).IsUnique();
        contract.HasAlternateKey(x => new { x.TenantId, x.CompanyId, x.OperationId });
        contract.Property(x => x.Price).HasPrecision(18, 2);
        contract.HasOne<Subscription>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        contract.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);

        var cancellation = model.Entity<MonthlyCancellation>();
        cancellation.ToTable("monthly_cancellation", "saas", t =>
            t.HasCheckConstraint("ck_cancellation_end", "ends_at > cancelled_at"));
        cancellation.HasKey(x => new { x.TenantId, x.OperationId, x.Revision });
        cancellation.HasAlternateKey(x => new { x.TenantId, x.CompanyId, x.OperationId, x.Revision });
        cancellation.HasOne<MonthlyContract>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.CompanyId, x.OperationId })
            .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.OperationId }).OnDelete(DeleteBehavior.Restrict);

        var restore = model.Entity<MonthlyRestore>();
        restore.ToTable("monthly_restore", "saas");
        restore.HasKey(x => new { x.TenantId, x.OperationId, x.Revision });
        restore.HasOne<MonthlyCancellation>().WithOne()
            .HasForeignKey<MonthlyRestore>(x => new { x.TenantId, x.CompanyId, x.OperationId, x.Revision })
            .HasPrincipalKey<MonthlyCancellation>(x => new { x.TenantId, x.CompanyId, x.OperationId, x.Revision }).OnDelete(DeleteBehavior.Restrict);

        var period = model.Entity<MonthlyPeriod>();
        period.ToTable("monthly_period", "saas", t => t.HasCheckConstraint("ck_monthly_period",
            "number >= 0 AND ends_at > starts_at"));
        period.HasKey(x => new { x.TenantId, x.OperationId, x.Number });
        period.HasOne<MonthlyContract>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.OperationId })
            .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.OperationId }).OnDelete(DeleteBehavior.Restrict);
        period.HasOne<BillingInvoice>().WithOne().HasForeignKey<MonthlyPeriod>(x => new { x.TenantId, x.CompanyId, x.InvoiceId })
            .OnDelete(DeleteBehavior.Restrict);

        var seat = model.Entity<SeatReservation>();
        seat.ToTable("seat_reservation", "saas");
        seat.HasKey(x => new { x.TenantId, x.SubjectId });
        seat.HasIndex(x => new { x.TenantId, x.ExpiresAt });
        seat.HasOne<Subscription>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);

        var claim = model.Entity<SeatClaim>();
        claim.ToTable("seat_claim", "saas");
        claim.HasKey(x => new { x.TenantId, x.CompanyId, x.Invitation, x.SourceId });
        claim.HasIndex(x => new { x.TenantId, x.SubjectKey, x.ExpiresAt });
        claim.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);

        var bill = model.Entity<BillingInvoice>();
        bill.ToTable("invoice", "saas", t => t.HasCheckConstraint("ck_invoice_total", "total > 0"));
        bill.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        bill.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);
        bill.HasOne<Subscription>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        bill.Property(x => x.Total).HasPrecision(18, 2);

        var paid = model.Entity<ApprovedPayment>();
        paid.ToTable("payment", "saas", t => t.HasCheckConstraint("ck_payment_amount", "amount > 0"));
        paid.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        paid.HasOne<BillingInvoice>().WithOne().HasForeignKey<ApprovedPayment>(x => new { x.TenantId, x.CompanyId, x.InvoiceId })
            .OnDelete(DeleteBehavior.Restrict);
        paid.HasIndex(x => x.EventId).IsUnique();
        paid.HasIndex(x => x.PaymentId).IsUnique();
        paid.Property(x => x.Amount).HasPrecision(18, 2);

        var refund = model.Entity<PaymentRefund>();
        refund.ToTable("payment_refund", "saas");
        refund.HasKey(x => new { x.TenantId, x.CompanyId, x.ApprovedPaymentId });
        refund.HasOne<ApprovedPayment>().WithOne().HasForeignKey<PaymentRefund>(
            x => new { x.TenantId, x.CompanyId, x.ApprovedPaymentId }).OnDelete(DeleteBehavior.Restrict);
        refund.HasIndex(x => x.EventId).IsUnique();

        var credit = model.Entity<RefundCredit>();
        credit.ToTable("refund_credit", "saas", t => t.HasCheckConstraint("ck_refund_credit_amount",
            "amount > 0 AND cumulative_amount >= amount"));
        credit.HasKey(x => new { x.TenantId, x.CompanyId, x.ApprovedPaymentId, x.CumulativeAmount });
        credit.HasOne<ApprovedPayment>().WithMany().HasForeignKey(
            x => new { x.TenantId, x.CompanyId, x.ApprovedPaymentId }).OnDelete(DeleteBehavior.Restrict);
        credit.Property(x => x.Amount).HasPrecision(18, 2);
        credit.Property(x => x.CumulativeAmount).HasPrecision(18, 2);
        credit.HasIndex(x => x.EventId).IsUnique();

        var notice = model.Entity<RefundNotice>();
        notice.ToTable("refund_notice", "saas", t => t.HasCheckConstraint("ck_refund_notice_total", "cumulative_amount > 0"));
        notice.HasKey(x => new { x.TenantId, x.CompanyId, x.InvoiceId, x.PaymentId, x.CumulativeAmount });
        notice.HasOne<BillingInvoice>().WithMany().HasForeignKey(
            x => new { x.TenantId, x.CompanyId, x.InvoiceId }).OnDelete(DeleteBehavior.Restrict);
        notice.Property(x => x.CumulativeAmount).HasPrecision(18, 2);
        notice.HasIndex(x => x.EventId).IsUnique();

        var dismissal = model.Entity<RefundDismissal>();
        dismissal.ToTable("refund_dismissal", "saas", t => t.HasCheckConstraint("ck_refund_dismissal_reason",
            "length(btrim(reason)) BETWEEN 1 AND 500"));
        dismissal.HasKey(x => new { x.TenantId, x.CompanyId, x.InvoiceId, x.PaymentId, x.CumulativeAmount });
        dismissal.HasOne<RefundNotice>().WithOne().HasForeignKey<RefundDismissal>(
            x => new { x.TenantId, x.CompanyId, x.InvoiceId, x.PaymentId, x.CumulativeAmount }).OnDelete(DeleteBehavior.Restrict);
        dismissal.Property(x => x.CumulativeAmount).HasPrecision(18, 2);
        dismissal.Property(x => x.Reason).HasMaxLength(500);

        foreach (var entity in new[] { restore.Metadata, cancellation.Metadata, contract.Metadata, period.Metadata, plan.Metadata, seat.Metadata, claim.Metadata, bill.Metadata, paid.Metadata, refund.Metadata, credit.Metadata, notice.Metadata, dismissal.Metadata })
            foreach (var property in entity.GetProperties())
                property.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
    }
}

/// <summary>Signals that provider evidence disagrees with the payment already recorded for this scope.</summary>
internal sealed class PaymentConflict(string message) : InvalidOperationException(message);

/// <summary>Coordinates capacity reservations and verified payment changes using a scoped session and a controllable clock.</summary>
internal sealed class TenantBilling(CompanySession session, TimeProvider clock)
{
    /// <summary>Selects cancellation decisions awaiting their effective date.</summary>
    internal static IQueryable<MonthlyCancellation> PendingCancellations(AppDbContext db) =>
        db.Set<MonthlyCancellation>().Where(c => !db.Set<MonthlyRestore>()
            .Any(r => r.OperationId == c.OperationId && r.Revision == c.Revision));

    /// <summary>Serializes competing billing changes in the tenant scope.</summary>
    internal static Task Lock(AppDbContext db, CancellationToken ct) => db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({db.Scope.TenantId.ToString()}, 75))", ct);

    /// <summary>Attempts to reserve capacity for the subject under the current license limit.</summary>
    internal Task<bool> ReserveAsync(CompanyScope scope, Guid subject, DateTime expiresAt, CancellationToken ct = default) =>
        session.RunAsync(scope, async (db, token) =>
        {
            await Lock(db, token);
            var now = clock.GetUtcNow().UtcDateTime;
            if (subject == Guid.Empty || expiresAt.Kind != DateTimeKind.Utc || expiresAt <= now)
                throw new ArgumentException("Invalid seat reservation.");
            expiresAt = expiresAt.AddTicks(-(expiresAt.Ticks % 10)); // PostgreSQL timestamps use microseconds.
            if (expiresAt <= now) throw new ArgumentException("Invalid seat expiration.");
            var seats = db.Set<SeatReservation>();
            var current = await seats.SingleOrDefaultAsync(x => x.SubjectId == subject, token);
            if (current != null && current.ExpiresAt >= expiresAt) return true;
            var plan = await db.Set<Subscription>().SingleAsync(token);
            var cancellations = PendingCancellations(db);
            var limit = plan.PlanVersionId == SignupPlan.Essential &&
                (await db.Set<BusinessTrial>().AnyAsync(x => x.StartedAt <= now && now < x.EndsAt, token)
                 || await db.Set<MonthlyContract>().AnyAsync(x => x.StartsAt <= now &&
                     !cancellations.Any(c => c.OperationId == x.OperationId && c.EndsAt <= now), token))
                ? SignupPlan.BusinessUsers : plan.UserLimit;
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(now, "America/Sao_Paulo"));
            var additional = await db.Database.SqlQuery<long>(
                $"SELECT saas.additional_seats({day}) AS \"Value\"").SingleAsync(token);
            var identities = await db.Set<SeatClaim>().Where(x => x.ExpiresAt == null || x.ExpiresAt > now)
                .Select(x => x.SubjectKey).Distinct().CountAsync(token);
            if (identities + await seats.CountAsync(x => x.SubjectId != subject && x.ExpiresAt > now, token) >= limit + additional)
                return false;
            var next = new SeatReservation(scope.TenantId, subject, expiresAt);
            if (current == null) db.Add(next);
            else db.Entry(current).CurrentValues.SetValues(next);
            return true;
        }, ct);

    /// <summary>Selects refund notices that still require reconciliation.</summary>
    internal static IQueryable<RefundNotice> PendingNotices(AppDbContext db) =>
        db.Set<RefundNotice>().Where(x => !db.Set<ApprovedPayment>().Any(p =>
            p.InvoiceId == x.InvoiceId && p.PaymentId == x.PaymentId) &&
            !db.Set<RefundDismissal>().Any(d => d.InvoiceId == x.InvoiceId && d.PaymentId == x.PaymentId &&
                d.CumulativeAmount >= x.CumulativeAmount));

    /// <summary>Applies a verified full refund to its invoice and associated capacity.</summary>
    internal Task<Guid?> ApplyFullRefundAsync(CompanyScope scope, Guid invoice, string eventId,
        string paymentId, decimal amount, CancellationToken ct = default) =>
        ApplyRefundAsync(scope, invoice, eventId, paymentId, amount, amount, ct);

    /// <summary>Reconciles a provider refund against the recorded payment and retains unresolved evidence.</summary>
    internal Task<Guid?> ApplyRefundAsync(CompanyScope scope, Guid invoice, string eventId,
        string paymentId, decimal amount, decimal cumulative, CancellationToken ct = default) =>
        session.RunAsync(scope, async (db, token) =>
        {
            if (cumulative <= 0 || cumulative > amount || decimal.Round(cumulative, 2) != cumulative)
                throw new PaymentConflict("Invalid refund total.");
            ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
            ArgumentException.ThrowIfNullOrWhiteSpace(paymentId);
            await Lock(db, token);
            var payment = await db.Set<ApprovedPayment>().SingleOrDefaultAsync(x => x.InvoiceId == invoice, token);
            if (payment == null || payment.PaymentId != paymentId)
            {
                if (!await db.Set<BillingInvoice>().AnyAsync(x => x.Id == invoice && x.Total == amount, token) ||
                    await db.Set<ApprovedPayment>().AnyAsync(x => x.PaymentId == paymentId, token))
                    throw new PaymentConflict("Invoice or payment mismatch.");
                var notices = db.Set<RefundNotice>();
                if (await notices.AnyAsync(x => x.EventId == eventId &&
                    (x.InvoiceId != invoice || x.PaymentId != paymentId || x.CumulativeAmount != cumulative), token) ||
                    await db.Set<RefundCredit>().AnyAsync(x => x.EventId == eventId, token))
                    throw new PaymentConflict("Conflicting notice.");
                if (!await notices.AnyAsync(x => x.InvoiceId == invoice && x.PaymentId == paymentId &&
                    x.CumulativeAmount >= cumulative, token))
                    db.Add(new RefundNotice(scope.TenantId, scope.CompanyId, invoice, paymentId,
                        cumulative, eventId, clock.GetUtcNow().UtcDateTime));
                return (Guid?)null;
            }
            if (payment.PaymentId != paymentId || payment.Amount != amount)
                throw new PaymentConflict("No matching approved payment.");
            var refunds = await db.Set<PaymentRefund>().Where(x =>
                x.ApprovedPaymentId == payment.Id || x.EventId == eventId).ToListAsync(token);
            if (refunds.Any(x => x.ApprovedPaymentId != payment.Id))
                throw new PaymentConflict("Conflicting refund.");
            if (refunds.Count != 0) return payment.Id;
            var credits = db.Set<RefundCredit>();
            var previous = await credits.Where(x => x.ApprovedPaymentId == payment.Id)
                .MaxAsync(x => (decimal?)x.CumulativeAmount, token) ?? 0m;
            if (cumulative <= previous) return payment.Id;
            if (await credits.AnyAsync(x => x.EventId == eventId, token))
                throw new PaymentConflict("Conflicting refund event.");
            RecordCredit(db, payment, eventId, cumulative, previous);
            return payment.Id;
        }, ct);

    /// <summary>Records the compensating credit for a previously approved payment.</summary>
    private void RecordCredit(AppDbContext db, ApprovedPayment payment, string eventId, decimal cumulative, decimal previous)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // Provider totals are cumulative. Only the difference from previously recorded credit belongs to this event.
        db.Add(new RefundCredit(payment.TenantId, payment.CompanyId, payment.Id,
            cumulative, cumulative - previous, eventId, now));
        if (cumulative == payment.Amount)
            db.Add(new PaymentRefund(payment.TenantId, payment.CompanyId, payment.Id, eventId, now));
    }

    // Only after provider verification. A payment is the settlement, never a mutable invoice flag.
    /// <summary>Applies an approved provider payment once and reconciles related billing state.</summary>
    internal Task<Guid> ApplyApprovedAsync(CompanyScope scope, Guid invoice, string eventId,
        string paymentId, decimal amount, CancellationToken ct = default) =>
        session.RunAsync(scope, async (db, token) =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
            ArgumentException.ThrowIfNullOrWhiteSpace(paymentId);
            await Lock(db, token);
            var bill = await db.Set<BillingInvoice>().SingleOrDefaultAsync(x => x.Id == invoice, token);
            if (bill == null || bill.Total != amount) throw new PaymentConflict("Invoice or amount mismatch.");
            var matches = await db.Set<ApprovedPayment>().Where(x =>
                x.EventId == eventId || x.PaymentId == paymentId || x.InvoiceId == invoice).Take(2).ToListAsync(token);
            if (matches.Count > 1) throw new PaymentConflict("Conflicting identifiers.");
            var prior = matches.SingleOrDefault();
            if (prior != null)
            {
                if (prior.InvoiceId != invoice || prior.PaymentId != paymentId || prior.Amount != amount)
                    throw new PaymentConflict("Conflicting payment.");
                return prior.Id;
            }
            var result = new ApprovedPayment(scope.TenantId, scope.CompanyId, invoice, Ids.New(),
                eventId, paymentId, amount, clock.GetUtcNow().UtcDateTime);
            db.Add(result);
            var pending = await db.Set<RefundNotice>().Where(x => x.InvoiceId == invoice && x.PaymentId == paymentId)
                .OrderByDescending(x => x.CumulativeAmount).FirstOrDefaultAsync(token);
            if (pending != null)
                RecordCredit(db, result, pending.EventId, pending.CumulativeAmount, 0m);
            return result.Id;
        }, ct);
}
