using System.Globalization;
using System.Text.RegularExpressions;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Billing;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Platform;

// The plans, the subscriptions and the invoices of every company, for the operators (docs/10 §2,
// §3.3, §3.4). A plan is never deleted (a subscription points to it), only deactivated; one,
// the default, is the plan of the signup; one not public is offered by the operators only. The
// invoices: the list, the refunds (by Mercado Pago when paid there), the payment made outside
// it, and a new due date; and, on the subscription, the plan, the trial, the discounts and the
// credits. Every change is audited.

public static class PlatformBilling
{
    public static string Money(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero).ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>A value in reais: positive, with 2 decimals at most, up to max</summary>
    public static void CheckMoney(FieldErrors errors, string field, decimal? v, decimal max)
    {
        if (v is null)
        {
            errors.Add(field, RuleExtensions.NullMessage);
        }
        else if (v <= 0)
        {
            errors.Add(field, "deve ser maior que 0");
        }
        else if (v != Math.Round(v.Value, 2))
        {
            errors.Add(field, "no máximo 2 casas decimais");
        }
        else if (v > max)
        {
            errors.Add(field, "deve ser menor que ou igual à " + Money(max));
        }
    }

    public static void CheckText(FieldErrors errors, string field, string? v, int max, bool required = true)
    {
        if (required && string.IsNullOrWhiteSpace(v))
        {
            errors.Add(field, RuleExtensions.BlankMessage);
        }
        else if (v is not null && v.Length > max)
        {
            errors.Add(field, $"tamanho deve ser entre 0 e {max}");
        }
    }

    /// <summary>
    /// Runs the change on the subscription of the company of the path (locked), audits it and
    /// answers the company
    /// </summary>
    public static async Task<PlatformCompanyDetail> ChangeSubscription(AppDbContext db, Writes writes, AppSettings settings,
        AccessCache accesses, PlatformCaller caller, string? id, string action,
        Func<BillingTx, SubscriptionState, Task<Dictionary<string, object?>>> change, CancellationToken ct)
    {
        id ??= "";
        if (!Cnpj.IsValidTenant(id))
        {
            throw Problem.NotFound().ToException();
        }
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var tx = new BillingTx(db, settings, Clock.Now());
            var s = await Subscriptions.Load(db, id, true, tx.Now, ct) ?? throw Problem.NotFound().ToException();
            var data = await change(tx, s);
            await Subscriptions.Save(db, s, ct);
            await PlatformAuditLog.Add(db, caller, action, "company", id, data);
            await write.Commit(ct);
        }
        accesses.Invalidate();
        return await PlatformCompanies.Detail(db, id, ct);
    }

    /// <summary>
    /// Runs the change on the invoice of the path, with its subscription locked first (null for a
    /// company deleted), audits it and answers the invoice
    /// </summary>
    public static async Task<InvoiceDetail> ChangeInvoice(AppDbContext db, Writes writes, AppSettings settings, AccessCache accesses,
        PlatformCaller caller, string? path, string action,
        Func<BillingTx, SubscriptionState?, Invoice, Task<Dictionary<string, object?>>> change, CancellationToken ct)
    {
        var id = Ids.FromPath(path);
        var company = await db.Sql.Scalar<string>($"select company_id from invoice where id = {id}", ct)
            ?? throw Problem.NotFound().ToException();
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var tx = new BillingTx(db, settings, Clock.Now());
            var s = await Subscriptions.Load(db, company, true, tx.Now, ct);
            await db.Sql.Execute($"select 1 from invoice where id = {id} for update", ct);
            var inv = (await Billing.Invoices.Find(db, id, "", ct))!;
            var data = await change(tx, s, inv);
            await db.Sql.Update(inv, ct);
            if (s is not null)
            {
                await Subscriptions.Save(db, s, ct);
            }
            data["number"] = inv.Number;
            data["company"] = inv.CompanyId;
            await PlatformAuditLog.Add(db, caller, action, "invoice", id.ToString(), data);
            await write.Commit(ct);
        }
        accesses.Invalidate();
        var invoice = await Billing.Invoices.Find(db, id, "", ct);
        return await Billing.Invoices.Detail<InvoiceDetail>(db, invoice!, ct);
    }

    /// <summary>Moves the subscription after a change of its invoices</summary>
    public static async Task Settle(BillingTx tx, SubscriptionState? s, CancellationToken ct)
    {
        if (s is not null)
        {
            await Billing.Invoices.Settle(tx, s, ct);
        }
    }

    /// <summary>
    /// Prices the open invoices again after a change of the subscription, and settles it when
    /// one got paid by the credits; s takes the row as they left it
    /// </summary>
    public static async Task Repriced(BillingTx tx, SubscriptionState s, CancellationToken ct)
    {
        await Subscriptions.Save(tx.Db, s, ct);
        var now = (await Subscriptions.Load(tx.Db, s.CompanyId, false, tx.Now, ct))!;
        await Billing.Invoices.Reprice(tx, now, ct);
        await Billing.Invoices.Settle(tx, now, ct);
        s.Row = now.Row;
    }

    public static ProblemException NotOpen(Invoice inv) =>
        Problem.Conflict("invoice_not_open", $"A fatura {inv.Number} não está em aberto.").ToException();
}

/// <summary>GET /v1/platform/plans: every plan, with how many companies are on it</summary>
public sealed class ListPlatformPlans(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<PlatformPlanView>>
{
    public override void Configure()
    {
        Get("/v1/platform/plans");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var plans = await db.Sql.List<Plan>(order: "t.active desc, t.sort_order, t.price", ct: ct);
        var counts = (await db.Sql.Rows($"select plan_id, count(*) from subscription where status <> 'canceled' group by plan_id",
            r => (r.GetGuid(0), r.GetInt64(1)), ct)).ToDictionary(r => r.Item1, r => r.Item2);
        var rows = plans.Select(p => (p, Companies: counts.GetValueOrDefault(p.Id))).ToList();
        await Send.OkAsync(rows.Select(r =>
        {
            var view = PlanView.Of<PlatformPlanView>(r.p);
            return new PlatformPlanView
            {
                Id = view.Id, Code = view.Code, Name = view.Name, Description = view.Description, Price = view.Price,
                MaxUsers = view.MaxUsers, MaxStores = view.MaxStores, MaxFiscalDocuments = view.MaxFiscalDocuments, Active = view.Active, Public = view.Public,
                IsDefault = view.IsDefault, SortOrder = view.SortOrder, Companies = r.Companies,
            };
        }).ToList(), ct);
    }
}

public sealed partial class PlanRequest
{
    public string? Code { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public decimal? Price { get; set; }
    public int? MaxUsers { get; set; }
    public int? MaxStores { get; set; }
    public int? MaxFiscalDocuments { get; set; }
    public bool? Active { get; set; }
    public bool? Public { get; set; }
    public bool? IsDefault { get; set; }
    public int? SortOrder { get; set; }

    [GeneratedRegex("^[a-z0-9_-]+$")]
    private static partial Regex CodePattern();

    /// <summary>The request checked, with the defaults of what it left out</summary>
    public void Check()
    {
        var errors = new FieldErrors();
        PlatformBilling.CheckText(errors, "code", Code, 50);
        if (!errors.Has("code") && !CodePattern().IsMatch(Code!))
        {
            errors.Add("code", "só letras minúsculas, números, - e _");
        }
        PlatformBilling.CheckText(errors, "name", Name, 100);
        PlatformBilling.CheckText(errors, "description", Description, 500, required: false);
        if (Price is not { } price)
        {
            errors.Add("price", RuleExtensions.NullMessage);
        }
        else if (price < 0)
        {
            errors.Add("price", "deve ser maior que ou igual à 0");
        }
        else if (price != Math.Round(price, 2))
        {
            errors.Add("price", "no máximo 2 casas decimais");
        }
        else if (price >= 10_000_000_000m)
        {
            errors.Add("price", "grande demais");
        }
        if (MaxUsers < 1)
        {
            errors.Add("maxUsers", "deve ser maior que ou igual à 1, ou nulo (sem limite)");
        }
        if (MaxStores < 1)
        {
            errors.Add("maxStores", "deve ser maior que ou igual à 1, ou nulo (sem limite)");
        }
        if (MaxFiscalDocuments < 1)
        {
            errors.Add("maxFiscalDocuments", "deve ser maior que ou igual à 1, ou nulo (sem limite)");
        }
        Active ??= true;
        Public ??= true;
        IsDefault ??= false;
        SortOrder ??= 0;
        if (IsDefault.Value && !(Active.Value && Public.Value))
        {
            errors.Add("isDefault", "o plano padrão é ativo e público");
        }
        errors.ThrowIfAny();
        Code = Code!.Trim();
        Name = Name!.Trim();
    }

    /// <summary>
    /// Writes the plan (new or existing): a new default takes the place of the old; the default
    /// is never left without another
    /// </summary>
    public async Task Save(AppDbContext db, Plan plan, bool create, DateTime now, CancellationToken ct)
    {
        var sql = db.Sql;
        if (await sql.Exists<Plan>($"t.code = {Code} and t.id <> {plan.Id}", ct))
        {
            throw Problem.Conflict("duplicate", "Já existe um plano com este código.").ToException();
        }
        if (!create && !IsDefault!.Value && plan.IsDefault)
        {
            throw Problem.Invalid("isDefault", "marque outro plano como padrão antes").ToException();
        }
        if (IsDefault!.Value)
        {
            await sql.Execute($"update plan set is_default = false, updated_at = {now} where is_default and id <> {plan.Id}", ct);
        }
        plan.Code = Code!;
        plan.Name = Name!;
        plan.Description = Description;
        plan.Price = Price!.Value;
        plan.MaxUsers = MaxUsers;
        plan.MaxStores = MaxStores;
        plan.MaxFiscalDocuments = MaxFiscalDocuments;
        plan.Active = Active!.Value;
        plan.Public = Public!.Value;
        plan.IsDefault = IsDefault.Value;
        plan.SortOrder = SortOrder!.Value;
        if (create)
        {
            plan.CreatedAt = now;
            await sql.Insert(plan, ct);
        }
        else
        {
            plan.UpdatedAt = now;
            await sql.Update(plan, ct);
        }
    }
}

/// <summary>POST /v1/platform/plans</summary>
public sealed class CreatePlan(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : Endpoint<PlanRequest, PlanView>
{
    public override void Configure()
    {
        Post("/v1/platform/plans");
    }

    public override async Task HandleAsync(PlanRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        r.Check();
        var plan = new Plan { Id = Ids.New() };
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            await r.Save(db, plan, true, Clock.Now(), ct);
            await PlatformAuditLog.Add(db, caller, "plan.created", "plan", plan.Id.ToString(), new Dictionary<string, object?> { ["code"] = r.Code });
            await write.Commit(ct);
        }
        HttpContext.Response.Headers.Location = Origin.Base(HttpContext.Request) + "/v1/platform/plans/" + plan.Id;
        await Send.ResponseAsync(PlanView.Of(plan), 201, ct);
    }
}

/// <summary>PUT /v1/platform/plans/{id}: the whole plan; a new price is charged from the next invoice of each company on it</summary>
public sealed class UpdatePlan(AppDbContext db, Writes writes, PlatformAuthenticator authenticator) : Endpoint<PlanRequest, PlanView>
{
    public override void Configure()
    {
        Put("/v1/platform/plans/{id}");
    }

    public override async Task HandleAsync(PlanRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        r.Check();
        Plan plan;
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            await db.Sql.Lock<Plan>(id, ct);
            plan = await db.Sql.Find<Plan>(id, ct)
                ?? throw Problem.NotFound().ToException();
            await r.Save(db, plan, false, Clock.Now(), ct);
            await PlatformAuditLog.Add(db, caller, "plan.updated", "plan", id.ToString(),
                new Dictionary<string, object?> { ["code"] = r.Code, ["price"] = PlatformBilling.Money(r.Price!.Value) });
            await write.Commit(ct);
        }
        await Send.OkAsync(PlanView.Of(plan), ct);
    }
}

public sealed class SubscriptionPlanRequest
{
    public Guid? PlanId { get; set; }
}

/// <summary>
/// POST /v1/platform/companies/{id}/subscription/plan: the operator moves the company to any
/// active plan now (public or not), even when its usage passes the limits (it then only cannot
/// grow); a change scheduled by the owner is dropped
/// </summary>
public sealed class SetCompanyPlan(AppDbContext db, Writes writes, AppSettings settings, AccessCache accesses,
    PlatformAuthenticator authenticator) : Endpoint<SubscriptionPlanRequest, PlatformCompanyDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/companies/{id}/subscription/plan");
    }

    public override async Task HandleAsync(SubscriptionPlanRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        if (r.PlanId is not { } planId)
        {
            throw Problem.Invalid("planId", RuleExtensions.NullMessage).ToException();
        }
        await Send.OkAsync(await PlatformBilling.ChangeSubscription(db, writes, settings, accesses, caller,
            Route<string>("id", isRequired: false), "subscription.plan_changed", async (tx, s) =>
            {
                var code = (await db.Sql.First<Plan>($"t.id = {planId} and t.active", ct: ct))?.Code
                    ?? throw Problem.InvalidReference("planId").ToException();
                s.Row.PlanId = planId;
                s.Row.NextPlanId = null;
                s.Row.UpdatedAt = tx.Now;
                await PlatformBilling.Repriced(tx, s, ct);
                return new Dictionary<string, object?> { ["from"] = s.Plan.Code, ["to"] = code };
            }, ct), ct);
    }
}

public sealed class TrialRequest
{
    public DateTime? TrialEndsAt { get; set; }
}

/// <summary>
/// POST /v1/platform/companies/{id}/subscription/trial: a new end of the trial, in the future; a
/// company read only that never paid goes back to its trial
/// </summary>
public sealed class ExtendTrial(AppDbContext db, Writes writes, AppSettings settings, AccessCache accesses,
    PlatformAuthenticator authenticator) : Endpoint<TrialRequest, PlatformCompanyDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/companies/{id}/subscription/trial");
    }

    public override async Task HandleAsync(TrialRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        if (r.TrialEndsAt is not { } end)
        {
            throw Problem.Invalid("trialEndsAt", RuleExtensions.NullMessage).ToException();
        }
        if (end <= DateTime.UtcNow)
        {
            throw Problem.Invalid("trialEndsAt", "deve ser uma data futura").ToException();
        }
        await Send.OkAsync(await PlatformBilling.ChangeSubscription(db, writes, settings, accesses, caller,
            Route<string>("id", isRequired: false), "subscription.trial_extended", async (tx, s) =>
            {
                // Still in the trial: never paid a month (past due or read only by the first invoice)
                if (s.Row.PeriodEnd is not null || s.Row.Status == "canceled")
                {
                    throw Problem.Conflict("not_trialing", "A empresa não está no teste grátis.").ToException();
                }
                // The invoice of the old end goes; the job makes the one of the new end
                await Billing.Invoices.VoidOpen(tx, s.CompanyId, ct);
                s.Row.TrialEndsAt = end;
                s.Row.UpdatedAt = tx.Now;
                await Billing.Invoices.Settle(tx, s, ct);
                return new Dictionary<string, object?> { ["trialEndsAt"] = JsonConventions.Instant(end) };
            }, ct), ct);
    }
}

public sealed class DiscountRequest
{
    public decimal? Percent { get; set; }
    public int? Months { get; set; }
}

/// <summary>
/// PUT /v1/platform/companies/{id}/subscription/discount: { percent, months }, a discount on the
/// invoices of the months that start in the next months (months null: all); percent null or 0
/// takes it away
/// </summary>
public sealed class SetDiscount(AppDbContext db, Writes writes, AppSettings settings, AccessCache accesses,
    PlatformAuthenticator authenticator) : Endpoint<DiscountRequest, PlatformCompanyDetail>
{
    public override void Configure()
    {
        Put("/v1/platform/companies/{id}/subscription/discount");
    }

    public override async Task HandleAsync(DiscountRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var off = r.Percent is null or 0m;
        var errors = new FieldErrors();
        if (!off)
        {
            PlatformBilling.CheckMoney(errors, "percent", r.Percent, 100m);
            if (r.Months is < 1 or > 120)
            {
                errors.Add("months", "deve estar entre 1 e 120, ou nulo (sempre)");
            }
        }
        errors.ThrowIfAny();
        await Send.OkAsync(await PlatformBilling.ChangeSubscription(db, writes, settings, accesses, caller,
            Route<string>("id", isRequired: false), "subscription.discount_changed", async (tx, s) =>
            {
                var data = new Dictionary<string, object?> { ["percent"] = null };
                s.Row.DiscountPercent = null;
                s.Row.DiscountUntil = null;
                if (!off)
                {
                    s.Row.DiscountPercent = r.Percent;
                    data["percent"] = PlatformBilling.Money(r.Percent!.Value);
                    data["months"] = r.Months;
                    if (r.Months is { } months)
                    {
                        s.Row.DiscountUntil = tx.Now.AddMonths(months);
                    }
                }
                s.Row.UpdatedAt = tx.Now;
                await PlatformBilling.Repriced(tx, s, ct);
                return data;
            }, ct), ct);
    }
}

public sealed class CreditRequest
{
    public decimal? Amount { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// POST /v1/platform/companies/{id}/credits: { amount, reason }, a credit taken from the next
/// invoices (the open one at once)
/// </summary>
public sealed class GrantCredit(AppDbContext db, Writes writes, AppSettings settings, AccessCache accesses,
    PlatformAuthenticator authenticator) : Endpoint<CreditRequest, PlatformCompanyDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/companies/{id}/credits");
    }

    public override async Task HandleAsync(CreditRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var errors = new FieldErrors();
        PlatformBilling.CheckMoney(errors, "amount", r.Amount, 100_000m);
        PlatformBilling.CheckText(errors, "reason", r.Reason, 500);
        errors.ThrowIfAny();
        await Send.OkAsync(await PlatformBilling.ChangeSubscription(db, writes, settings, accesses, caller,
            Route<string>("id", isRequired: false), "credit.granted", async (tx, s) =>
            {
                var reason = r.Reason!.Trim();
                await db.Sql.Insert(new CompanyCredit
                {
                    Id = Ids.New(), CompanyId = s.CompanyId, Amount = r.Amount!.Value, Reason = reason, AccountId = caller.AccountId,
                    CreatedAt = tx.Now,
                }, ct);
                await PlatformBilling.Repriced(tx, s, ct);
                return new Dictionary<string, object?> { ["amount"] = PlatformBilling.Money(r.Amount.Value), ["reason"] = reason };
            }, ct), ct);
    }
}

/// <summary>GET /v1/platform/invoices?q=&amp;status=&amp;companyId=: the newest first</summary>
public sealed class ListPlatformInvoices(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<InvoiceView>>
{
    public override void Configure()
    {
        Get("/v1/platform/invoices");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var q = (parameters.Get("q") ?? "").Trim();
        var pattern = PlatformCompanies.Like(q);
        var upper = q.ToUpperInvariant();
        var status = parameters.Get("status") ?? "";
        var company = parameters.Get("companyId") ?? "";
        var now = Clock.Now();
        FormattableString where = $"""
            ({q} = '' or t.company_name ilike {pattern} or t.company_id = {upper} or t.number::text = {q})
            and ({status} = '' or t.status = {status} or ({status} = 'overdue' and t.status = 'open' and t.due_at < {now}))
            and ({company} = '' or t.company_id = {company})
            """;
        var total = await db.Sql.Count<Invoice>(where, ct);
        var list = await db.Sql.List<Invoice>(db.Sql.From<Invoice>(where)
            .Append($" order by t.created_at desc, t.number desc limit {size} offset {page * size}"), ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(await Billing.Invoices.Views(db, list, ct), ct);
    }
}

/// <summary>GET /v1/platform/invoices/{id}</summary>
public sealed class GetPlatformInvoice(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<InvoiceDetail>
{
    public override void Configure()
    {
        Get("/v1/platform/invoices/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var inv = await Billing.Invoices.Find(db, Ids.FromPath(Route<string>("id", isRequired: false)), "", ct)
            ?? throw Problem.NotFound().ToException();
        await Send.OkAsync(await Billing.Invoices.Detail<InvoiceDetail>(db, inv, ct), ct);
    }
}

[OptionalBody]
public sealed class RefundRequest
{
    public decimal? Amount { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// POST /v1/platform/invoices/{id}/refund: { amount (empty: all that is left), reason }; a
/// payment of Mercado Pago is refunded there; a manual one was given back outside
/// </summary>
public sealed class RefundInvoice(AppDbContext db, Writes writes, AppSettings settings, AccessCache accesses,
    PlatformAuthenticator authenticator) : Endpoint<RefundRequest, InvoiceDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/invoices/{id}/refund");
    }

    public override async Task HandleAsync(RefundRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await PlatformBilling.ChangeInvoice(db, writes, settings, accesses, caller, Route<string>("id", isRequired: false),
            "invoice.refunded", async (tx, _, inv) =>
            {
                var rest = Billing.Invoices.Refundable(inv);
                if (inv.Status != "paid" || rest <= 0)
                {
                    throw Problem.Conflict("invoice_not_paid", $"A fatura {inv.Number} não tem valor pago a reembolsar.").ToException();
                }
                var amount = r.Amount ?? rest;
                var errors = new FieldErrors();
                PlatformBilling.CheckMoney(errors, "amount", amount, rest);
                PlatformBilling.CheckText(errors, "reason", r.Reason, 500);
                errors.ThrowIfAny();
                var reason = r.Reason!.Trim();
                string? refundId = null;
                if (inv.MpPaymentId is { } payment && inv.PaymentMethod is { } method && method != "manual" && method != "credit")
                {
                    var mp = MercadoPago.Of(settings) ?? throw MercadoPago.Unavailable();
                    decimal? part = amount == Billing.Invoices.Paid(inv) ? null : amount;
                    var key = $"refund-{inv.Id}-{PlatformBilling.Money(inv.Refunded)}-{PlatformBilling.Money(amount)}";
                    refundId = await mp.RefundPayment(payment, part, key, ct);
                }
                await Billing.Invoices.RecordRefund(tx, inv, amount, reason, refundId, caller.AccountId, ct);
                return new Dictionary<string, object?> { ["amount"] = PlatformBilling.Money(amount), ["reason"] = reason };
            }, ct), ct);
    }
}

public sealed class MarkPaidRequest
{
    public string? Note { get; set; }
}

/// <summary>POST /v1/platform/invoices/{id}/mark-paid: { note }, the invoice paid outside Mercado Pago (manual)</summary>
public sealed class MarkInvoicePaid(AppDbContext db, Writes writes, AppSettings settings, AccessCache accesses,
    PlatformAuthenticator authenticator) : Endpoint<MarkPaidRequest, InvoiceDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/invoices/{id}/mark-paid");
    }

    public override async Task HandleAsync(MarkPaidRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var errors = new FieldErrors();
        PlatformBilling.CheckText(errors, "note", r.Note, 500);
        errors.ThrowIfAny();
        await Send.OkAsync(await PlatformBilling.ChangeInvoice(db, writes, settings, accesses, caller, Route<string>("id", isRequired: false),
            "invoice.marked_paid", async (tx, s, inv) =>
            {
                if (inv.Status != "open")
                {
                    throw PlatformBilling.NotOpen(inv);
                }
                var note = r.Note!.Trim();
                await Billing.Invoices.MarkPaid(tx, inv, "manual", inv.Total, null, note, s, ct);
                await PlatformBilling.Settle(tx, s, ct);
                return new Dictionary<string, object?> { ["note"] = note, ["total"] = PlatformBilling.Money(inv.Total) };
            }, ct), ct);
    }
}

public sealed class DueDateRequest
{
    public DateTime? DueAt { get; set; }
}

/// <summary>
/// POST /v1/platform/invoices/{id}/due-date: { dueAt } in the future; a company read only or past
/// due by it goes back to active (or trialing)
/// </summary>
public sealed class ChangeDueDate(AppDbContext db, Writes writes, AppSettings settings, AccessCache accesses,
    PlatformAuthenticator authenticator) : Endpoint<DueDateRequest, InvoiceDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/invoices/{id}/due-date");
    }

    public override async Task HandleAsync(DueDateRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        if (r.DueAt is not { } due)
        {
            throw Problem.Invalid("dueAt", RuleExtensions.NullMessage).ToException();
        }
        if (due <= DateTime.UtcNow)
        {
            throw Problem.Invalid("dueAt", "deve ser uma data futura").ToException();
        }
        await Send.OkAsync(await PlatformBilling.ChangeInvoice(db, writes, settings, accesses, caller, Route<string>("id", isRequired: false),
            "invoice.due_changed", async (tx, s, inv) =>
            {
                if (inv.Status != "open")
                {
                    throw PlatformBilling.NotOpen(inv);
                }
                var from = inv.DueAt;
                inv.DueAt = due;
                inv.DueSoonSentAt = null;
                inv.OverdueSentAt = null;
                inv.ReadOnlySentAt = null;
                inv.UpdatedAt = tx.Now;
                await tx.Db.Sql.Update(inv, ct);
                await PlatformBilling.Settle(tx, s, ct);
                return new Dictionary<string, object?> { ["from"] = JsonConventions.Instant(from), ["to"] = JsonConventions.Instant(due) };
            }, ct), ct);
    }
}
