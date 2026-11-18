using System.Text.RegularExpressions;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Billing;

// /v1/billing (docs/10 §3.3, §3.4): every member reads the subscription (the clients warn about
// the end of the trial and the read only); the owner (billing.manage) changes the plan and pays
// the invoices. These routes write even when the company is read only (Authenticator), to pay.

public static partial class BillingAccess
{
    public const string Manage = "billing.manage";

    /// <summary>The caller with an active membership, and its company</summary>
    public static async Task<(Caller Caller, string Company)> Member(Authenticator authenticator)
    {
        var caller = await authenticator.Caller();
        var company = caller.Company();
        if (!caller.Access.Active)
        {
            throw Problem.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.").ToException();
        }
        return (caller, company);
    }

    /// <summary>The caller with billing.manage (the owner)</summary>
    public static async Task<(Caller Caller, string Company)> Manager(Authenticator authenticator)
    {
        var (caller, company) = await Member(authenticator);
        caller.Require(Manage);
        return (caller, company);
    }

    /// <summary>The invoice of the path, of the company, or 404</summary>
    public static async Task<Invoice> InvoiceOf(AppDbContext db, string? path, string company, CancellationToken ct)
    {
        var id = Ids.FromPath(path);
        return await Invoices.Find(db, id, company, ct) ?? throw Problem.NotFound().ToException();
    }

    public static ProblemException NotOpen(Invoice inv) =>
        Problem.Conflict("invoice_not_open", $"A fatura {inv.Number} não está em aberto.").ToException();

    /// <summary>The client of Mercado Pago, or 503 billing_unavailable without the token or the public key</summary>
    public static MercadoPago Client(AppSettings settings) =>
        MercadoPago.Of(settings) is { } mp && settings.MercadoPagoPublicKey.Length > 0 ? mp : throw MercadoPago.Unavailable();

    [GeneratedRegex("^[0-9]{1,30}$")]
    public static partial Regex PaymentId();
}

/// <summary>GET /v1/billing/subscription; 404 for a company without one</summary>
public sealed class GetSubscription(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<SubscriptionView>
{
    public override void Configure()
    {
        Get("/v1/billing/subscription");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (_, company) = await BillingAccess.Member(authenticator);
        var s = await Subscriptions.Load(db, company, false, Clock.Now(), ct) ?? throw Problem.NotFound().ToException();
        await Send.OkAsync(s.View(), ct);
    }
}

/// <summary>GET /v1/billing/plans: the active public plans, the cheapest first</summary>
public sealed class ListBillingPlans(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<List<PlanView>>
{
    public override void Configure()
    {
        Get("/v1/billing/plans");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await BillingAccess.Member(authenticator);
        var plans = await db.Plans.AsNoTracking().Where(p => p.Active && p.Public).OrderBy(p => p.SortOrder).ThenBy(p => p.Price)
            .ToListAsync(ct);
        await Send.OkAsync(plans.Select(PlanView.Of).ToList(), ct);
    }
}

public sealed class PlanChangeRequest
{
    public Guid? PlanId { get; set; }
}

/// <summary>
/// PUT /v1/billing/subscription/plan (billing.manage): in the trial, or to a plan that costs as
/// much or more, the plan changes now; to a cheaper one, at the end of the period (nextPlan).
/// Either way the usage must fit the plan. The current plan again cancels a change scheduled.
/// </summary>
public sealed class ChangeSubscriptionPlan(AppDbContext db, Writes writes, AppSettings settings, Authenticator authenticator)
    : Endpoint<PlanChangeRequest, SubscriptionView>
{
    public override void Configure()
    {
        Put("/v1/billing/subscription/plan");
        AllowAnonymous();
    }

    public override async Task HandleAsync(PlanChangeRequest request, CancellationToken ct)
    {
        var (caller, company) = await BillingAccess.Member(authenticator);
        if (request.PlanId is not { } planId)
        {
            throw Problem.Invalid("planId", Common.Validation.RuleExtensions.NullMessage).ToException();
        }
        caller.Require(BillingAccess.Manage);
        SubscriptionState s;
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            var now = Clock.Now();
            s = await Subscriptions.Load(db, company, true, now, ct) ?? throw Problem.NotFound().ToException();
            if (s.Row.Status == "canceled")
            {
                throw Problem.Conflict("subscription_canceled", "A assinatura foi cancelada. Fale com o suporte.").ToException();
            }
            var target = await db.Plans.FirstOrDefaultAsync(p => p.Id == planId && p.Active && p.Public, ct)
                ?? throw Problem.InvalidReference("planId").ToException();
            if (target.Id == s.Plan.Id)
            {
                s.Row.NextPlanId = null;
            }
            else if (s.Row.Status == "trialing" || target.Price >= s.Plan.Price)
            {
                Subscriptions.Fits(target, s.Users, s.Stores);
                s.Row.PlanId = target.Id;
                s.Row.NextPlanId = null;
            }
            else
            {
                Subscriptions.Fits(target, s.Users, s.Stores);
                s.Row.NextPlanId = target.Id;
            }
            s.Row.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            // The open invoice follows the plan of the next month
            s = (await Subscriptions.Load(db, company, false, now, ct))!;
            await Invoices.Reprice(new BillingTx(db, settings, now), s, ct);
            s = (await Subscriptions.Load(db, company, false, now, ct))!;
            await write.Commit(ct);
        }
        await Send.OkAsync(s.View(), ct);
    }
}

/// <summary>GET /v1/billing/invoices (billing.manage): the newest first</summary>
public sealed class ListBillingInvoices(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<List<InvoiceView>>
{
    public override void Configure()
    {
        Get("/v1/billing/invoices");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (_, company) = await BillingAccess.Manager(authenticator);
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var query = db.Invoices.AsNoTracking().Where(i => i.CompanyId == company && i.Status != "void");
        var total = await query.LongCountAsync(ct);
        var list = await query.OrderByDescending(i => i.PeriodStart).ThenByDescending(i => i.Number)
            .Skip(page * size).Take(size).ToListAsync(ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(await Invoices.Views(db, list, ct), ct);
    }
}

/// <summary>GET /v1/billing/invoices/{id} (billing.manage), with its refunds</summary>
public sealed class GetBillingInvoice(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<InvoiceDetail>
{
    public override void Configure()
    {
        Get("/v1/billing/invoices/{id}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (_, company) = await BillingAccess.Manager(authenticator);
        var inv = await BillingAccess.InvoiceOf(db, Route<string>("id", isRequired: false), company, ct);
        await Send.OkAsync(await Invoices.Detail<InvoiceDetail>(db, inv, ct), ct);
    }
}

/// <summary>
/// The Pix of the invoice still to be paid (its total, a few minutes left), so the owner sees
/// the same QR code again instead of a second Pix; null when there is none. A Pix paid
/// meanwhile pays the invoice.
/// </summary>
public static class WaitingPix
{
    public static async Task<MpPayment?> Of(MercadoPago mp, Payments payments, Invoice inv, CancellationToken ct)
    {
        if (inv.PendingPaymentId is not { } pending)
        {
            return null;
        }
        var p = await mp.GetPayment(pending, ct);
        if (p.Status == "approved")
        {
            await payments.Sync(p, ct);
            return p;
        }
        if (p.Method != "pix" || p.Status != "pending" || p.TransactionAmount != inv.Total
            || p.DateOfExpiration is not { } expires || expires < Clock.Now().AddMinutes(2))
        {
            return null;
        }
        return p;
    }
}

/// <summary>
/// GET /v1/billing/invoices/{id}/checkout (billing.manage): what the Payment Brick of the
/// frontend needs to pay the open invoice (the public key, the amount, the e-mail of the
/// payer) and the Pix still waiting, if any
/// </summary>
public sealed class GetCheckout(AppDbContext db, AppSettings settings, Payments payments, Authenticator authenticator)
    : EndpointWithoutRequest<CheckoutView>
{
    public override void Configure()
    {
        Get("/v1/billing/invoices/{id}/checkout");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (caller, company) = await BillingAccess.Manager(authenticator);
        var inv = await BillingAccess.InvoiceOf(db, Route<string>("id", isRequired: false), company, ct);
        if (inv.Status != "open")
        {
            throw BillingAccess.NotOpen(inv);
        }
        var mp = BillingAccess.Client(settings);
        var waiting = await WaitingPix.Of(mp, payments, inv, ct);
        await Send.OkAsync(new CheckoutView(settings.MercadoPagoPublicKey, inv.Total, caller.Email,
            waiting is not null && waiting.Status != "approved" ? waiting.View() : null), ct);
    }
}

public sealed class PaymentIdentification
{
    public string? Type { get; set; }
    public string? Number { get; set; }
}

public sealed class PaymentPayer
{
    public string? Email { get; set; }
    public PaymentIdentification? Identification { get; set; }
}

public sealed class PaymentRequest
{
    public string? PaymentMethodId { get; set; }
    public string? Token { get; set; }
    public string? IssuerId { get; set; }
    public PaymentPayer? Payer { get; set; }
}

/// <summary>
/// POST /v1/billing/invoices/{id}/payments (billing.manage): the payment of the open invoice by
/// the Checkout Transparente. The card is paid now (approved: the invoice is paid; rejected:
/// 422 payment_rejected); a Pix answers its QR code, kept in pending_payment_id and shown
/// again while it can be paid. X-Idempotency-Key (a uuid) makes a retry the same payment.
/// </summary>
public sealed partial class PayInvoice(AppDbContext db, Writes writes, AppSettings settings, Payments payments,
    Authenticator authenticator) : Endpoint<PaymentRequest, PaymentAnswer>
{
    private static readonly Dictionary<string, string> Reasons = new()
    {
        ["cc_rejected_insufficient_amount"] = "O cartão não tem limite para este valor.",
        ["cc_rejected_bad_filled_security_code"] = "O código de segurança do cartão não confere.",
        ["cc_rejected_bad_filled_date"] = "A validade do cartão não confere.",
        ["cc_rejected_bad_filled_card_number"] = "O número do cartão não confere.",
        ["cc_rejected_bad_filled_other"] = "Confira os dados do cartão.",
        ["cc_rejected_call_for_authorize"] = "O banco do cartão pede que você autorize o pagamento. Ligue para ele e tente de novo.",
        ["cc_rejected_card_disabled"] = "O cartão está desativado. Fale com o banco ou use outro.",
        ["cc_rejected_duplicated_payment"] = "Um pagamento igual acabou de ser feito. Use outro cartão ou aguarde.",
        ["cc_rejected_high_risk"] = "O pagamento foi recusado pela análise de segurança. Tente Pix ou outro cartão.",
        ["cc_rejected_max_attempts"] = "Muitas tentativas com este cartão. Use outro ou Pix.",
    };

    [GeneratedRegex("^[a-z_]{2,30}$")]
    private static partial Regex MethodPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{8,200}$")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("^[0-9]{11}$|^[0-9]{14}$")]
    private static partial Regex DocumentPattern();

    public override void Configure()
    {
        Post("/v1/billing/invoices/{id}/payments");
        AllowAnonymous();
    }

    /// <summary>The request checked, as the client of Mercado Pago takes it</summary>
    private static MpPaymentRequest Read(PaymentRequest r, Caller caller)
    {
        var errors = new FieldErrors();
        var method = "";
        string token = "", issuer = "", email = caller.Email, documentType = "", documentNumber = "";
        if (r.PaymentMethodId is null || !MethodPattern().IsMatch(r.PaymentMethodId))
        {
            errors.Add("paymentMethodId", "deve ser pix ou a bandeira do cartão");
        }
        else
        {
            method = r.PaymentMethodId;
        }
        if (method != "pix" && method != "")
        {
            if (r.Token is null || !TokenPattern().IsMatch(r.Token))
            {
                errors.Add("token", "deve ser o token do cartão");
            }
            else
            {
                token = r.Token;
            }
            if (!string.IsNullOrEmpty(r.IssuerId))
            {
                if (!BillingAccess.PaymentId().IsMatch(r.IssuerId))
                {
                    errors.Add("issuerId", "deve ser um número");
                }
                issuer = r.IssuerId;
            }
        }
        if (r.Payer is { } payer)
        {
            if (!string.IsNullOrEmpty(payer.Email))
            {
                if (!payer.Email.Contains('@') || payer.Email.Length > 254)
                {
                    errors.Add("payer.email", "deve ser um e-mail");
                }
                email = payer.Email.Trim();
            }
            if (payer.Identification?.Number is { Length: > 0 } number)
            {
                var digits = new string(number.Where(char.IsAsciiDigit).ToArray());
                if (!DocumentPattern().IsMatch(digits))
                {
                    errors.Add("payer.identification.number", "deve ser um CPF ou um CNPJ");
                }
                (documentType, documentNumber) = (digits.Length == 14 ? "CNPJ" : "CPF", digits);
            }
        }
        errors.ThrowIfAny();
        return new MpPaymentRequest(method, token, issuer, email, documentType, documentNumber);
    }

    public override async Task HandleAsync(PaymentRequest raw, CancellationToken ct)
    {
        var (caller, company) = await BillingAccess.Manager(authenticator);
        var inv = await BillingAccess.InvoiceOf(db, Route<string>("id", isRequired: false), company, ct);
        var request = Read(raw, caller);
        if (inv.Status != "open")
        {
            throw BillingAccess.NotOpen(inv);
        }
        var mp = BillingAccess.Client(settings);
        if (request.PaymentMethodId == "pix" && await WaitingPix.Of(mp, payments, inv, ct) is { } waiting)
        {
            await Answer(company, waiting, ct);
            return;
        }
        var key = HttpContext.Request.Headers["X-Idempotency-Key"].ToString();
        if (!Guid.TryParse(key, out _))
        {
            key = Ids.New().ToString();
        }
        var p = await mp.CreatePayment(settings, inv, await Subscriptions.PlanName(db, inv.PlanId, ct), request, "payment-" + key, ct);
        if (p.Status == "approved")
        {
            await payments.Sync(p, ct);
        }
        else if (p.Waiting)
        {
            await using var write = await writes.BeginGlobal(caller.UserId, ct);
            await db.Invoices.Where(i => i.Id == inv.Id && i.Status == "open").ExecuteUpdateAsync(u => u
                .SetProperty(i => i.PendingPaymentId, p.Id).SetProperty(i => i.UpdatedAt, Clock.Now()), ct);
            await write.Commit(ct);
        }
        else
        {
            throw new Problem(422, "payment_rejected", "Pagamento recusado",
                Reasons.GetValueOrDefault(p.StatusDetail, "O pagamento foi recusado. Tente outro cartão ou Pix.")).ToException();
        }
        await Answer(company, p, ct);
    }

    /// <summary>The payment with the invoice as it is now</summary>
    private async Task Answer(string company, MpPayment p, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var inv = await BillingAccess.InvoiceOf(db, Route<string>("id", isRequired: false), company, ct);
        await Send.OkAsync(new PaymentAnswer(p.View(), await Invoices.Detail<InvoiceDetail>(db, inv, ct)), ct);
    }
}

public sealed class ConfirmRequest
{
    public string? PaymentId { get; set; }
}

/// <summary>
/// POST /v1/billing/invoices/{id}/confirm (billing.manage): while a Pix (or a card in review)
/// waits, the frontend asks the API to read the payment from Mercado Pago, without waiting for
/// the webhook (which does not reach a local API)
/// </summary>
public sealed class ConfirmPayment(AppDbContext db, AppSettings settings, Payments payments, Authenticator authenticator)
    : Endpoint<ConfirmRequest, InvoiceConfirmation>
{
    public override void Configure()
    {
        Post("/v1/billing/invoices/{id}/confirm");
        AllowAnonymous();
    }

    public override async Task HandleAsync(ConfirmRequest request, CancellationToken ct)
    {
        var (_, company) = await BillingAccess.Manager(authenticator);
        var inv = await BillingAccess.InvoiceOf(db, Route<string>("id", isRequired: false), company, ct);
        if (request.PaymentId is null || !BillingAccess.PaymentId().IsMatch(request.PaymentId))
        {
            throw Problem.Invalid("paymentId", "deve ser o número do pagamento").ToException();
        }
        var mp = BillingAccess.Client(settings);
        var payment = await mp.GetPayment(request.PaymentId, ct);
        if (payment.ExternalReference != inv.Id.ToString())
        {
            throw Problem.Invalid("paymentId", "não é um pagamento desta fatura").ToException();
        }
        await payments.Sync(payment, ct);
        db.ChangeTracker.Clear();
        inv = await BillingAccess.InvoiceOf(db, Route<string>("id", isRequired: false), company, ct);
        var view = await Invoices.Detail<InvoiceConfirmation>(db, inv, ct);
        view.PaymentStatus = payment.Status;
        await Send.OkAsync(view, ct);
    }
}
