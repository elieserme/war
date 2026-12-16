using System.Globalization;
using Decisao.Api.Common;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Billing;

/// <summary>A change of the billing: the context (in a transaction), the settings and the clock of the change</summary>
public sealed record BillingTx(AppDbContext Db, AppSettings Settings, DateTime Now);

/// <summary>
/// The invoices (docs/10 §3.4). A subscription is paid through period_end (or, never paid, is
/// in its trial until trial_ends_at); the invoice of the next month is made
/// BILLING_INVOICE_DAYS_BEFORE days before that end, due on it. A paid invoice moves the
/// period once its month starts. The status of the subscription follows from its open
/// invoices: none due, active (or trialing); due, past_due; due for BILLING_GRACE_DAYS,
/// read_only. Locks: the subscription first (Load with lockRow), then its invoices, everywhere.
/// </summary>
public static class Invoices
{
    public const long BillingLock = 1_004;


    /// <summary>What was paid: the amount received, or the total</summary>
    public static decimal Paid(Invoice i) => i.PaidAmount ?? i.Total;

    /// <summary>What can still be refunded of a paid invoice</summary>
    public static decimal Refundable(Invoice i) => i.Status != "paid" ? 0m : Math.Max(Paid(i) - i.Refunded, 0m);

    private static decimal Round2(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero);

    /// <summary>The invoice (of the company, when given), or null</summary>
    public static Task<Invoice?> Find(AppDbContext db, Guid id, string company = "", CancellationToken ct = default) =>
        db.Invoices.FirstOrDefaultAsync(i => i.Id == id && (company == "" || i.CompanyId == company), ct);

    /// <summary>The invoice with its refunds</summary>
    public static async Task<T> Detail<T>(AppDbContext db, Invoice inv, CancellationToken ct = default) where T : InvoiceDetail, new()
    {
        var view = InvoiceView.Of<T>(inv, await Subscriptions.PlanName(db, inv.PlanId, ct));
        view.Nfse = (await Nfse(db, [inv.Id], ct)).GetValueOrDefault(inv.Id);
        view.Refunds = await (
                from r in db.InvoiceRefunds.AsNoTracking()
                join a in db.PlatformAccounts on r.AccountId equals a.Id into accounts
                from a in accounts.DefaultIfEmpty()
                where r.InvoiceId == inv.Id
                orderby r.CreatedAt, r.Id
                select new RefundView(r.Id, r.Amount, r.Reason, r.MpRefundId, a == null ? null : a.Name, r.CreatedAt))
            .ToListAsync(ct);
        return view;
    }

    /// <summary>The views of the invoices, with the names of their plans</summary>
    public static async Task<List<InvoiceView>> Views(AppDbContext db, IReadOnlyList<Invoice> list, CancellationToken ct = default)
    {
        var ids = list.Select(i => i.PlanId).Distinct().ToList();
        var names = await db.Plans.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var notes = await Nfse(db, list.Select(i => i.Id).ToList(), ct);
        return list.Select(i =>
        {
            var view = InvoiceView.Of(i, names.GetValueOrDefault(i.PlanId, ""));
            view.Nfse = notes.GetValueOrDefault(i.Id);
            return view;
        }).ToList();
    }

    /// <summary>The latest NFS-e of each invoice that has one</summary>
    private static async Task<Dictionary<Guid, InvoiceNfse>> Nfse(AppDbContext db, List<Guid> invoices, CancellationToken ct)
    {
        if (invoices.Count == 0)
        {
            return [];
        }
        var rows = await db.PlatformFiscalDocuments.AsNoTracking().Where(d => invoices.Contains(d.InvoiceId))
            .OrderBy(d => d.CreatedAt).Select(d => new { d.InvoiceId, d.Id, d.Status, d.Number, d.Environment }).ToListAsync(ct);
        var latest = new Dictionary<Guid, InvoiceNfse>();
        foreach (var r in rows)
        {
            latest[r.InvoiceId] = new InvoiceNfse(r.Id, r.Status, r.Number, r.Environment);
        }
        return latest;
    }

    /// <summary>The same day of the next month, or its last day (31/01 → 28/02), in São Paulo</summary>
    public static DateTime AddMonth(DateTime t) => (t + Clock.SaoPaulo).AddMonths(1) - Clock.SaoPaulo;

    /// <summary>
    /// Sets the amounts of an open invoice: the plan of the subscription from then (the
    /// scheduled one, if any), its discount, and the credits; a new total drops the Pix waiting
    /// for the old one. A total of zero is paid at once, by the credits.
    /// </summary>
    private static async Task Price(BillingTx tx, SubscriptionState s, Invoice inv, CancellationToken ct)
    {
        var db = tx.Db;
        var plan = s.NextPlan ?? s.Plan;
        var amount = plan.Price;
        var discount = 0m;
        if (s.Row.DiscountPercent is { } percent && (s.Row.DiscountUntil is null || inv.PeriodStart < s.Row.DiscountUntil))
        {
            discount = Round2(amount * percent / 100m);
        }
        db.CompanyCredits.RemoveRange(await db.CompanyCredits.Where(c => c.InvoiceId == inv.Id).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        var balance = await Subscriptions.Credit(db, s.CompanyId, ct);
        var rest = amount - discount;
        var credit = 0m;
        if (balance > 0)
        {
            credit = Math.Min(balance, rest);
            db.CompanyCredits.Add(new CompanyCredit
            {
                Id = Ids.New(), CompanyId = s.CompanyId, Amount = -credit, InvoiceId = inv.Id, Reason = "Abatido na fatura",
                CreatedAt = tx.Now,
            });
        }
        var total = rest - credit;
        if (inv.Total != total)
        {
            inv.PendingPaymentId = null;
        }
        inv.PlanId = plan.Id;
        inv.Amount = amount;
        inv.Discount = discount;
        inv.CreditApplied = credit;
        inv.Total = total;
        inv.UpdatedAt = tx.Now;
        await db.SaveChangesAsync(ct);
        if (total == 0)
        {
            await MarkPaid(tx, inv, "credit", 0m, null, null, ct);
        }
    }

    /// <summary>
    /// Prices again the open invoices of the subscription (locked by Load), after a change of
    /// its plan, discount or credits
    /// </summary>
    public static async Task Reprice(BillingTx tx, SubscriptionState s, CancellationToken ct = default)
    {
        await tx.Db.SaveChangesAsync(ct);
        var open = await tx.Db.Invoices.Where(i => i.CompanyId == s.CompanyId && i.Status == "open").ToListAsync(ct);
        foreach (var inv in open)
        {
            await Price(tx, s, inv, ct);
        }
    }

    /// <summary>Makes the invoice of the next month when its time has come; true when it did</summary>
    private static async Task<bool> Generate(BillingTx tx, SubscriptionState s, CancellationToken ct)
    {
        var db = tx.Db;
        var end = s.Row.PeriodEnd ?? s.Row.TrialEndsAt;
        if (s.Row.Status == "canceled" || end is null || tx.Now < end.Value.AddDays(-tx.Settings.BillingInvoiceDaysBefore))
        {
            return false;
        }
        var start = end.Value;
        if (await db.Invoices.AnyAsync(i => i.CompanyId == s.CompanyId && i.PeriodStart == start
                && (i.Status == "open" || i.Status == "paid"), ct))
        {
            return false;
        }
        var company = await db.Companies.AsNoTracking().Where(c => c.Id == s.CompanyId)
            .Select(c => new { c.TradeName, c.LegalName }).FirstAsync(ct);
        var inv = new Invoice
        {
            Id = Ids.New(), CompanyId = s.CompanyId,
            CompanyName = string.IsNullOrEmpty(company.TradeName) ? company.LegalName : company.TradeName,
            PlanId = s.Plan.Id, PeriodStart = start, PeriodEnd = AddMonth(start), Status = "open", DueAt = start,
            CreatedAt = tx.Now,
        };
        db.Invoices.Add(inv);
        await db.SaveChangesAsync(ct);
        await Price(tx, s, inv, ct);
        if (inv.Status == "open")
        {
            await Notify(tx, inv, "invoice_created", ct);
        }
        return true;
    }

    /// <summary>
    /// Pays the open invoice: by Mercado Pago (its payment), by hand (manual, with a note), or
    /// by the credits (credit, zero). The caller settles the subscription after.
    /// </summary>
    public static async Task MarkPaid(BillingTx tx, Invoice inv, string method, decimal amount, string? payment, string? note,
        CancellationToken ct = default)
    {
        inv.Status = "paid";
        inv.PaidAt = tx.Now;
        inv.PaymentMethod = method;
        inv.PaidAmount = amount;
        inv.MpPaymentId = payment ?? inv.MpPaymentId;
        inv.Note = note ?? inv.Note;
        inv.PendingPaymentId = null;
        inv.UpdatedAt = tx.Now;
        if (amount > 0 && await tx.Db.Subscriptions.FirstOrDefaultAsync(s => s.CompanyId == inv.CompanyId, ct) is { } subscription)
        {
            subscription.LastPaidAt = tx.Now;
            subscription.UpdatedAt = tx.Now;
        }
        await tx.Db.SaveChangesAsync(ct);
        // The partner's share (docs/10 §3.5)
        await Commissions.Earn(tx, inv, amount, ct);
        // Its NFS-e, when decisao.net issues them (docs/11 §8)
        await Fiscal.PlatformFiscal.QueueInvoice(tx.Db, tx.Settings, inv.Id, tx.Now, ct);
        await Notify(tx, inv, "invoice_paid", ct);
    }

    /// <summary>Adds a refund to the paid invoice (the whole paid: refunded)</summary>
    public static async Task RecordRefund(BillingTx tx, Invoice inv, decimal amount, string reason, string? refund, Guid? account,
        CancellationToken ct = default)
    {
        tx.Db.InvoiceRefunds.Add(new InvoiceRefund
        {
            Id = Ids.New(), InvoiceId = inv.Id, Amount = amount, Reason = reason, MpRefundId = refund, AccountId = account,
            CreatedAt = tx.Now,
        });
        await Commissions.TakeBack(tx, inv, amount, ct);
        inv.Refunded += amount;
        inv.Status = inv.Refunded < Paid(inv) ? "paid" : "refunded";
        inv.UpdatedAt = tx.Now;
        await tx.Db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Cancels the open invoices of the company, giving back their credits (the trial extended:
    /// the job makes a new one for the new end)
    /// </summary>
    public static async Task VoidOpen(BillingTx tx, string company, CancellationToken ct = default)
    {
        var db = tx.Db;
        await db.SaveChangesAsync(ct);
        var open = await db.Invoices.Where(i => i.CompanyId == company && i.Status == "open").ToListAsync(ct);
        var ids = open.Select(i => i.Id).ToList();
        db.CompanyCredits.RemoveRange(await db.CompanyCredits.Where(c => c.InvoiceId != null && ids.Contains(c.InvoiceId.Value)).ToListAsync(ct));
        foreach (var inv in open)
        {
            inv.Status = "void";
            inv.PendingPaymentId = null;
            inv.UpdatedAt = tx.Now;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Moves the period of the subscription (locked by Load) by its paid invoices whose month
    /// started, and sets its status by the open ones; true when the status changed
    /// </summary>
    public static async Task<bool> Settle(BillingTx tx, SubscriptionState s, CancellationToken ct = default)
    {
        var db = tx.Db;
        var row = s.Row;
        if (row.Status == "canceled")
        {
            return false;
        }
        await db.SaveChangesAsync(ct);
        var periodEnd = row.PeriodEnd;
        var months = await db.Invoices.AsNoTracking()
            .Where(i => i.CompanyId == row.CompanyId && i.Status == "paid" && i.PeriodStart <= tx.Now
                && (periodEnd == null || i.PeriodEnd > periodEnd))
            .OrderBy(i => i.PeriodStart).Select(i => new { i.PlanId, i.PeriodStart, i.PeriodEnd }).ToListAsync(ct);
        foreach (var m in months)
        {
            row.PeriodStart = m.PeriodStart;
            row.PeriodEnd = m.PeriodEnd;
            row.PlanId = m.PlanId;
            if (row.NextPlanId == m.PlanId)
            {
                row.NextPlanId = null;
            }
            row.UpdatedAt = tx.Now;
        }
        var due = await db.Invoices.Where(i => i.CompanyId == row.CompanyId && i.Status == "open")
            .MinAsync(i => (DateTime?)i.DueAt, ct);
        var grace = tx.Settings.BillingGraceDays;
        var status = due is { } d && tx.Now >= d.AddDays(grace) ? "read_only"
            : due is { } d2 && tx.Now >= d2 ? "past_due"
            : row.PeriodEnd is not null ? "active"
            : "trialing";
        var changed = status != row.Status;
        if (changed)
        {
            row.Status = status;
            row.UpdatedAt = tx.Now;
        }
        await db.SaveChangesAsync(ct);
        return changed;
    }

    /// <summary>The e-mails of the open invoices: due tomorrow, overdue, read only</summary>
    private static async Task Reminders(BillingTx tx, string company, CancellationToken ct)
    {
        var grace = tx.Settings.BillingGraceDays;
        var now = tx.Now;
        var open = await tx.Db.Invoices.Where(i => i.CompanyId == company && i.Status == "open").ToListAsync(ct);
        foreach (var inv in open)
        {
            var due = inv.DueAt;
            string template;
            int level; // 1 due soon, 2 overdue, 3 read only
            if (inv.ReadOnlySentAt is null && now >= due.AddDays(grace))
            {
                (template, level) = ("subscription_read_only", 3);
            }
            else if (inv.OverdueSentAt is null && now >= due && now < due.AddDays(grace))
            {
                (template, level) = ("invoice_overdue", 2);
            }
            else if (inv.DueSoonSentAt is null && now >= due.AddHours(-24) && now < due)
            {
                (template, level) = ("invoice_due_soon", 1);
            }
            else
            {
                continue;
            }
            // The later e-mails stand for the earlier ones not sent (a job that did not run)
            inv.DueSoonSentAt ??= now;
            if (level >= 2)
            {
                inv.OverdueSentAt ??= now;
            }
            if (level >= 3)
            {
                inv.ReadOnlySentAt ??= now;
            }
            await Notify(tx, inv, template, ct);
        }
        await tx.Db.SaveChangesAsync(ct);
    }

    private static string Day(DateTime t) => Clock.Text(t);

    /// <summary>A value in reais as people read it (R$ 1.234,56)</summary>
    public static string Brl(decimal d)
    {
        var text = Round2(d).ToString("F2", CultureInfo.InvariantCulture);
        var sign = "";
        if (text.StartsWith('-'))
        {
            (sign, text) = ("-", text[1..]);
        }
        var (whole, cents) = (text[..^3], text[^2..]);
        var groups = new List<string>();
        while (whole.Length > 3)
        {
            groups.Insert(0, whole[^3..]);
            whole = whole[..^3];
        }
        groups.Insert(0, whole);
        return sign + "R$ " + string.Join(".", groups) + "," + cents;
    }

    /// <summary>E-mails the active owners of the company (not blocked) about the invoice</summary>
    private static async Task Notify(BillingTx tx, Invoice inv, string template, CancellationToken ct)
    {
        var db = tx.Db;
        var owners = await (
            from uc in db.UserCompanies
            join u in db.CustomUsers on uc.UserId equals u.Id
            where uc.CompanyId == inv.CompanyId && uc.Status == "active" && uc.Roles.Contains("owner") && u.BlockedAt == null
            orderby u.Email
            select new { u.Name, u.Email }).ToListAsync(ct);
        var total = template == "invoice_paid" ? Paid(inv) : inv.Total;
        var plan = await Subscriptions.PlanName(db, inv.PlanId, ct);
        var grace = tx.Settings.BillingGraceDays;
        foreach (var o in owners)
        {
            await MailOutbox.Enqueue(db, inv.CompanyId, o.Email, template, new Dictionary<string, string>
            {
                ["name"] = o.Name, ["company"] = inv.CompanyName, ["number"] = inv.Number.ToString(CultureInfo.InvariantCulture),
                ["total"] = Brl(total), ["plan"] = plan, ["period"] = Day(inv.PeriodStart) + " a " + Day(inv.PeriodEnd),
                ["dueOn"] = Day(inv.DueAt), ["readOnlyOn"] = Day(inv.DueAt.AddDays(grace)),
                ["link"] = tx.Settings.WebUrl + "/settings/billing",
            });
        }
    }

    /// <summary>
    /// The job of the invoices (hourly, one replica at a time by an advisory lock): for each
    /// subscription, the invoice of the next month when due to be made, the period moved by the
    /// invoices paid, the status by the open ones, and the reminders. The invoices made, and
    /// the companies whose status changed.
    /// </summary>
    public static async Task<(int Made, int Changed)> Run(AppDbContext db, AppSettings settings, AccessCache accesses,
        ILogger log, DateTime now, CancellationToken ct = default)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"select pg_try_advisory_lock({BillingLock}) as \"Value\"").SingleAsync(ct))
            {
                return (0, 0);
            }
            try
            {
                var companies = await db.Subscriptions.AsNoTracking().Where(s => s.Status != "canceled")
                    .OrderBy(s => s.CompanyId).Select(s => s.CompanyId).ToListAsync(ct);
                int made = 0, changed = 0;
                foreach (var company in companies)
                {
                    try
                    {
                        var (m, c) = await Cycle(db, settings, accesses, company, now, ct);
                        made += m ? 1 : 0;
                        changed += c ? 1 : 0;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        log.LogWarning(e, "Billing of {Company} failed", company);
                    }
                }
                return (made, changed);
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"select pg_advisory_unlock({BillingLock})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>The job for one company (the tests run it with their own clock)</summary>
    public static async Task<(bool Made, bool Changed)> Cycle(AppDbContext db, AppSettings settings, AccessCache accesses,
        string company, DateTime now, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear();
        bool made, changed;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var s = await Subscriptions.Load(db, company, true, now, ct);
            if (s is null)
            {
                return (false, false);
            }
            var tx = new BillingTx(db, settings, now);
            made = await Generate(tx, s, ct);
            changed = await Settle(tx, s, ct);
            await Reminders(tx, company, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        db.ChangeTracker.Clear();
        if (changed)
        {
            accesses.Invalidate();
        }
        return (made, changed);
    }
}
