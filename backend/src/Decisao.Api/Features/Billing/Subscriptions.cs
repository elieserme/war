using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Billing;

/// <summary>
/// The subscription of a company with what goes with it: its plans, its usage, the balance of
/// its credits and the open invoice due first. Row is tracked by the context of the load.
/// </summary>
public sealed class SubscriptionState
{
    public required Subscription Row { get; init; }
    public required Plan Plan { get; set; }
    public Plan? NextPlan { get; set; }
    public long Users { get; init; }
    public long Stores { get; init; }
    public long FiscalDocuments { get; init; }
    public decimal Credit { get; init; }
    public Invoice? Open { get; init; }
    public string? OpenPlanName { get; init; }

    public string CompanyId => Row.CompanyId;

    public SubscriptionView View() => new()
    {
        Status = Row.Status, ReadOnly = Row.Status == "read_only", Plan = PlanView.Of(Plan),
        NextPlan = NextPlan is null ? null : PlanView.Of(NextPlan), TrialEndsAt = Row.TrialEndsAt,
        PeriodStart = Row.PeriodStart, PeriodEnd = Row.PeriodEnd, LastPaidAt = Row.LastPaidAt,
        Usage = new UsageView(Users, Stores, FiscalDocuments), DiscountPercent = Row.DiscountPercent, DiscountUntil = Row.DiscountUntil,
        Credit = Credit, OpenInvoice = Open is null ? null : InvoiceView.Of(Open, OpenPlanName ?? ""), CreatedAt = Row.CreatedAt,
    };
}

/// <summary>
/// The subscription of a company to a plan (docs/10 §3.3): the trial started at the signup,
/// the limits of the plan (users and stores) checked where they grow. The plans and the
/// subscriptions are global tables: the platform manages them across the companies.
/// </summary>
public static class Subscriptions
{
    /// <summary>
    /// The subscription of the company with its usage (lockRow: for update, for a change that
    /// depends on it), or null when the company has none
    /// </summary>
    public static async Task<SubscriptionState?> Load(AppDbContext db, string company, bool lockRow, DateTime now,
        CancellationToken ct = default)
    {
        var row = lockRow
            ? await db.Subscriptions.FromSql($"select * from subscription where company_id = {company} for update").FirstOrDefaultAsync(ct)
            : await db.Subscriptions.FirstOrDefaultAsync(s => s.CompanyId == company, ct);
        if (row is null)
        {
            return null;
        }
        var plan = await db.Plans.FirstAsync(p => p.Id == row.PlanId, ct);
        var next = row.NextPlanId is { } nextId ? await db.Plans.FirstAsync(p => p.Id == nextId, ct) : null;
        var (users, stores) = await Usage(db, company, now, ct);
        var open = await db.Invoices.Where(i => i.CompanyId == company && i.Status == "open")
            .OrderBy(i => i.DueAt).ThenBy(i => i.Number).FirstOrDefaultAsync(ct);
        return new SubscriptionState
        {
            Row = row, Plan = plan, NextPlan = next, Users = users, Stores = stores,
            FiscalDocuments = await Fiscal.FiscalLimits.MonthDocuments(db, company, now, ct), Credit = await Credit(db, company, ct),
            Open = open, OpenPlanName = open is null ? null : await PlanName(db, open.PlanId, ct),
        };
    }

    public static Task<string> PlanName(AppDbContext db, Guid plan, CancellationToken ct = default) =>
        db.Plans.Where(p => p.Id == plan).Select(p => p.Name).FirstAsync(ct);

    /// <summary>
    /// What the limits count: the users (active memberships and invitations still pending) and
    /// the stores of the company
    /// </summary>
    public static async Task<(long Users, long Stores)> Usage(AppDbContext db, string company, DateTime now,
        CancellationToken ct = default)
    {
        var members = await db.Memberships.IgnoreQueryFilters().LongCountAsync(m => m.TenantId == company && m.Status == "active", ct);
        var invited = await db.Invitations.LongCountAsync(i => i.CompanyId == company && i.Status == "pending" && i.ExpiresAt > now, ct);
        var stores = await db.Stores.IgnoreQueryFilters().LongCountAsync(s => s.TenantId == company, ct);
        return (members + invited, stores);
    }

    /// <summary>The balance of the credits of the company (grants less what invoices took)</summary>
    public static async Task<decimal> Credit(AppDbContext db, string company, CancellationToken ct = default) =>
        await db.CompanyCredits.Where(c => c.CompanyId == company).SumAsync(c => (decimal?)c.Amount, ct) ?? 0m;

    /// <summary>
    /// Subscribes a new company to the default plan, in its trial; without a default, the first
    /// active public plan; without any plan, the company has no subscription (no limits)
    /// </summary>
    public static async Task Start(AppDbContext db, string company, int trialDays, DateTime now, CancellationToken ct = default)
    {
        var plan = await db.Plans.Where(p => p.Active && p.Public)
            .OrderByDescending(p => p.IsDefault).ThenBy(p => p.SortOrder).ThenBy(p => p.Price)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (plan is null)
        {
            return;
        }
        db.Subscriptions.Add(new Subscription
        {
            CompanyId = company, PlanId = plan.Value, Status = "trialing", TrialEndsAt = now.AddDays(trialDays), CreatedAt = now,
        });
    }

    /// <summary>409 plan_limit for what passes the plan</summary>
    public static ProblemException PlanLimit(string detail) =>
        Problem.Conflict("plan_limit", detail + " Troque de plano em Configurações > Assinatura.").ToException();

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>Nothing when the usage fits the plan, else 409 plan_limit</summary>
    public static void Fits(Plan p, long users, long stores)
    {
        if (p.MaxUsers is { } maxUsers && users > maxUsers)
        {
            throw PlanLimit($"O plano {p.Name} permite até {Plural(maxUsers, "usuário", "usuários")}, e a empresa tem {users} (com os convites pendentes).");
        }
        if (p.MaxStores is { } maxStores && stores > maxStores)
        {
            throw PlanLimit($"O plano {p.Name} permite até {Plural(maxStores, "loja", "lojas")}, e a empresa tem {stores}.");
        }
    }

    /// <summary>
    /// Runs after a change that adds a user to the company (an invitation, its acceptance, a
    /// membership active again), its rows saved: the users must fit the plan. The subscription
    /// is locked, so two of these in parallel are counted one after the other.
    /// </summary>
    public static async Task CheckUsers(AppDbContext db, string company, CancellationToken ct = default)
    {
        await db.SaveChangesAsync(ct);
        var s = await Load(db, company, true, Common.Clock.Now(), ct);
        if (s?.Plan.MaxUsers is { } max && s.Users > max)
        {
            throw PlanLimit($"O plano {s.Plan.Name} permite até {Plural(max, "usuário", "usuários")}, contando os convites pendentes.");
        }
    }

    /// <summary>Runs after a store is created or restored, its row saved: the stores must fit the plan</summary>
    public static async Task CheckStores(AppDbContext db, string company, CancellationToken ct = default)
    {
        await db.SaveChangesAsync(ct);
        var s = await Load(db, company, true, Common.Clock.Now(), ct);
        if (s?.Plan.MaxStores is { } max && s.Stores > max)
        {
            throw PlanLimit($"O plano {s.Plan.Name} permite até {Plural(max, "loja", "lojas")}.");
        }
    }
}
