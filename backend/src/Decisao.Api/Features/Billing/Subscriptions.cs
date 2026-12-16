using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Billing;

/// <summary>
/// The subscription of a company with what goes with it: its plans, its usage, the balance of
/// its credits and the open invoice due first. Row is not tracked: who changes it writes it
/// (<see cref="Subscriptions.Save"/>).
/// </summary>
public sealed class SubscriptionState
{
    public required Subscription Row { get; set; }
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
        var sql = db.Sql;
        if (lockRow)
        {
            await sql.Execute($"select 1 from subscription where company_id = {company} for update", ct);
        }
        var row = await sql.FirstAll<Subscription>($"t.company_id = {company}", ct: ct);
        if (row is null)
        {
            return null;
        }
        var plans = await sql.ListAll<Plan>($"t.id = {row.PlanId} or t.id = {row.NextPlanId}", ct: ct);
        var plan = plans.First(p => p.Id == row.PlanId);
        var next = row.NextPlanId is { } nextId ? plans.First(p => p.Id == nextId) : null;
        var (users, stores) = await Usage(db, company, now, ct);
        var open = await sql.FirstAll<Invoice>($"t.company_id = {company} and t.status = 'open'", "t.due_at, t.number", ct);
        return new SubscriptionState
        {
            Row = row, Plan = plan, NextPlan = next, Users = users, Stores = stores,
            FiscalDocuments = await Fiscal.FiscalLimits.MonthDocuments(db, company, now, ct), Credit = await Credit(db, company, ct),
            Open = open, OpenPlanName = open is null ? null : await PlanName(db, open.PlanId, ct),
        };
    }

    public static async Task<string> PlanName(AppDbContext db, Guid plan, CancellationToken ct = default) =>
        (await db.Sql.Scalar<string>($"select name from plan where id = {plan}", ct))!;

    /// <summary>Writes the subscription as it is now</summary>
    public static Task Save(AppDbContext db, SubscriptionState s, CancellationToken ct = default) => db.Sql.Update(s.Row, ct);

    /// <summary>
    /// What the limits count: the users (active memberships and invitations still pending) and
    /// the stores of the company
    /// </summary>
    public static async Task<(long Users, long Stores)> Usage(AppDbContext db, string company, DateTime now,
        CancellationToken ct = default)
    {
        var row = await db.Sql.Rows($"""
            select (select count(*) from membership m where m.tenant_id = {company} and m.status = 'active')
                + (select count(*) from invitation i where i.company_id = {company} and i.status = 'pending' and i.expires_at > {now}),
                (select count(*) from store s where s.tenant_id = {company})
            """, r => (r.GetInt64(0), r.GetInt64(1)), ct);
        return row[0];
    }

    /// <summary>The balance of the credits of the company (grants less what invoices took)</summary>
    public static async Task<decimal> Credit(AppDbContext db, string company, CancellationToken ct = default) =>
        await db.Sql.Scalar<decimal>($"select coalesce(sum(amount), 0) from company_credit where company_id = {company}", ct);

    /// <summary>
    /// Subscribes a new company to the default plan, in its trial; without a default, the first
    /// active public plan; without any plan, the company has no subscription (no limits)
    /// </summary>
    public static async Task Start(AppDbContext db, string company, int trialDays, string? referral, DateTime now,
        CancellationToken ct = default)
    {
        var plan = await db.Sql.FirstAll<Plan>($"t.active and t.public", "t.is_default desc, t.sort_order, t.price", ct);
        if (plan is null)
        {
            return;
        }
        var row = new Subscription
        {
            CompanyId = company, PlanId = plan.Id, Status = "trialing", TrialEndsAt = now.AddDays(trialDays), CreatedAt = now,
        };
        await Commissions.Refer(db, row, referral, now, ct);
        await db.Sql.Insert(row, ct);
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
        var s = await Load(db, company, true, Common.Clock.Now(), ct);
        if (s?.Plan.MaxUsers is { } max && s.Users > max)
        {
            throw PlanLimit($"O plano {s.Plan.Name} permite até {Plural(max, "usuário", "usuários")}, contando os convites pendentes.");
        }
    }

    /// <summary>Runs after a store is created or restored, its row saved: the stores must fit the plan</summary>
    public static async Task CheckStores(AppDbContext db, string company, CancellationToken ct = default)
    {
        var s = await Load(db, company, true, Common.Clock.Now(), ct);
        if (s?.Plan.MaxStores is { } max && s.Stores > max)
        {
            throw PlanLimit($"O plano {s.Plan.Name} permite até {Plural(max, "loja", "lojas")}.");
        }
    }
}
