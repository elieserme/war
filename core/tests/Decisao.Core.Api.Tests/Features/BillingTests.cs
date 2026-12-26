using System.Globalization;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The subscription, the plans and their limits, the read-only mode (docs/11)</summary>
[Collection("api")]
public sealed class BillingTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private static string Rfc3339(DateTime at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    [Fact]
    public async Task ASignupStartsATrial()
    {
        var o = await Api.SignUp("Loja Teste");
        var sub = (await Api.Get("/v1/billing/subscription", o)).Expect(200);
        Assert.Equal("trialing", sub.S("status"));
        Assert.Equal("false", sub.S("readOnly"));
        Assert.Equal("true", sub.S("plan.isDefault"));
        Assert.Equal("""{"users":1,"stores":1,"fiscalDocuments":0}""", sub.S("usage"));
        var left = sub.Instant("trialEndsAt") - DateTime.UtcNow;
        Assert.InRange(left.TotalDays, 13, 15);
        var plans = (await Api.Get("/v1/billing/plans", o)).Expect(200);
        Assert.True(plans.AsArray().Count >= 3);
        var seller = await Api.Member(o, "seller");
        (await Api.Get("/v1/billing/subscription", seller)).Expect(200);
        (await Api.Put("/v1/billing/subscription/plan", new { planId = plans.S("1.id") }, seller)).Problem(403, "forbidden");
        (await Api.Put("/v1/billing/subscription/plan", new { planId = Values.UuidV7() }, o)).Problem(422, "invalid_reference");
    }

    /// <summary>Users (with the pending invitations) and stores; a plan up now, one down at the end of the period, only when the company fits</summary>
    [Fact]
    public async Task ThePlanLimitsUsersAndStores()
    {
        var (op, _, _, _) = await Api.Operator();
        var small = await Api.Plan(op, "Pequeno", "10.00", 2, 1);
        var big = await Api.Plan(op, "Grande", "100.00", null, null);
        var middle = await Api.Plan(op, "Médio", "50.00", 5, 3);
        var o = await Api.SignUp("Loja Limite");
        (await Api.Post("/v1/platform/companies/" + o.CompanyId + "/subscription/plan", new { planId = small }, op)).Expect(200);
        var seller = await Api.RoleId(o, "seller");
        (await Api.Post("/v1/users/invitations", new { email = Values.Email("um"), roleIds = new[] { seller } }, o)).Expect(201);
        var two = Values.Email("dois");
        (await Api.Post("/v1/users/invitations", new { email = two, roleIds = new[] { seller } }, o)).Problem(409, "plan_limit");
        (await Api.Post("/v1/stores", new { name = "Filial" }, o)).Problem(409, "plan_limit");
        // Up, in the trial: now
        Assert.Equal(big, (await Api.Put("/v1/billing/subscription/plan", new { planId = big }, o)).Expect(200).S("plan.id"));
        (await Api.Post("/v1/stores", new { name = "Filial" }, o)).Expect(201);
        (await Api.Post("/v1/users/invitations", new { email = two, roleIds = new[] { seller } }, o)).Expect(201);
        // Down to a plan the company does not fit
        (await Api.Put("/v1/billing/subscription/plan", new { planId = small }, o)).Problem(409, "plan_limit");
        // Paying: down waits for the end of the period; the current plan again drops it
        await Api.Exec("update subscription set status = 'active' where company_id = $1", o.CompanyId);
        var down = (await Api.Put("/v1/billing/subscription/plan", new { planId = middle }, o)).Expect(200);
        Assert.Equal(big, down.S("plan.id"));
        Assert.Equal(middle, down.S("nextPlan.id"));
        Assert.Equal("null", (await Api.Put("/v1/billing/subscription/plan", new { planId = big }, o)).Expect(200).S("nextPlan"));
        // The operator sees it on the company
        var detail = (await Api.Get("/v1/platform/companies/" + o.CompanyId, op)).Expect(200);
        Assert.Equal("Grande", detail.S("subscription.plan.name"));
        Assert.Equal("""{"users":3,"stores":2,"fiscalDocuments":0}""", detail.S("subscription.usage"));
        Assert.Equal("Grande", (await Api.Get("/v1/platform/companies?q=" + o.CompanyId, op)).Expect(200).S("0.plan"));
    }

    [Fact]
    public async Task OnlyOneStoreCanTakeTheLastSlot()
    {
        var (op, _, _, _) = await Api.Operator();
        var planId = await Api.Plan(op, "Duas lojas", "50.00", null, 2);
        var owner = await Api.SignUp("Loja concorrente");
        (await Api.Post($"/v1/platform/companies/{owner.CompanyId}/subscription/plan", new { planId }, op)).Expect(200);
        var results = await Task.WhenAll(
            Api.Post("/v1/stores", new { name = "Filial A" }, owner),
            Api.Post("/v1/stores", new { name = "Filial B" }, owner));
        results.Single(r => r.Status == 409).Problem(409, "plan_limit");
        results.Single(r => r.Status == 201).Expect(201);
        Assert.Equal("2", (await Api.Get("/v1/billing/subscription", owner)).Expect(200).S("usage.stores"));
    }

    /// <summary>A company read only sees and changes its plan, but writes nothing else; a trial extended gives the writes back</summary>
    [Fact]
    public async Task AReadOnlyCompanyOnlyReads()
    {
        var (op, _, _, _) = await Api.Operator();
        var o = await Api.SignUp("Loja Pendente");
        (await Api.Post("/v1/colors", new { name = "Azul" }, o)).Expect(201);
        await Api.Exec("update subscription set status = 'read_only' where company_id = $1", o.CompanyId);
        (await Api.Post("/v1/colors", new { name = "Verde" }, o)).Problem(402, "subscription_read_only");
        (await Api.Get("/v1/colors", o)).Expect(200);
        var sub = (await Api.Get("/v1/billing/subscription", o)).Expect(200);
        Assert.Equal("true", sub.S("readOnly"));
        (await Api.Put("/v1/billing/subscription/plan", new { planId = sub.S("plan.id") }, o)).Expect(200);
        (await Api.Put("/v1/auth/me", new { name = "Dona Nova", phone = "11999998888" }, o)).Expect(200);
        // The operator extends the trial: writes again
        var trial = "/v1/platform/companies/" + o.CompanyId + "/subscription/trial";
        (await Api.Post(trial, new { trialEndsAt = "2020-01-01T00:00:00Z" }, op)).Invalid("trialEndsAt");
        var extended = (await Api.Post(trial, new { trialEndsAt = Rfc3339(DateTime.UtcNow.AddDays(10)) }, op)).Expect(200);
        Assert.Equal("trialing", extended.S("subscription.status"));
        (await Api.Post("/v1/colors", new { name = "Verde" }, o)).Expect(201);
        Assert.Equal("subscription.trial_extended",
            (await Api.Get("/v1/platform/audit?targetType=company&targetId=" + o.CompanyId, op)).Expect(200).S("0.action"));
    }

    /// <summary>The operators keep the plans: a code once, one default always</summary>
    [Fact]
    public async Task OperatorsKeepThePlans()
    {
        var (op, _, _, _) = await Api.Operator();
        var code = "e2e-" + Values.Unique();
        var body = new { code, name = "Plano", price = "19.90", maxUsers = 2, maxStores = (int?)null };
        var id = (await Api.Post("/v1/platform/plans", body, op)).Expect(201).S("id");
        (await Api.Post("/v1/platform/plans", body, op)).Problem(409, "duplicate");
        (await Api.Post("/v1/platform/plans", new { code = "Com Espaço", name = "X", price = "1" }, op)).Invalid("code");
        (await Api.Post("/v1/platform/plans", new { code = "x" + Values.Unique(), name = "X", price = "-1" }, op)).Invalid("price");
        (await Api.Post("/v1/platform/plans", new { code = "x" + Values.Unique(), name = "X", price = "1", maxUsers = 0 }, op)).Invalid("maxUsers");
        (await Api.Post("/v1/platform/plans", new { code = "x" + Values.Unique(), name = "X", price = "1", isDefault = true, @public = false }, op))
            .Invalid("isDefault");
        var edited = (await Api.Put("/v1/platform/plans/" + id, new
        {
            code, name = "Plano Novo", price = "29.90", maxUsers = (int?)null, active = false, @public = false,
        }, op)).Expect(200);
        Assert.Equal("29.90", edited.S("price"));
        Assert.Equal("null", edited.S("maxUsers"));
        Assert.Equal("false", edited.S("active"));
        var audit = (await Api.Get("/v1/platform/audit?targetType=plan&targetId=" + id, op)).Expect(200);
        Assert.Equal(["plan.create", "plan.update"], audit.All("action").Order());
        // An inactive plan is not offered to the companies
        var o = await Api.SignUp("Loja Planos");
        Assert.DoesNotContain(id, (await Api.Get("/v1/billing/plans", o)).Expect(200).All("id"));
        // The default is never unmarked but by marking another
        var def = (await Api.Get("/v1/platform/plans", op)).Expect(200).AsArray().First(p => p.S("isDefault") == "true");
        (await Api.Put("/v1/platform/plans/" + Values.UuidV7(), new
        {
            code = "x" + Values.Unique(), name = "Novo", price = "19.99", isDefault = true,
        }, op)).Expect(404);
        var plans = (await Api.Get("/v1/platform/plans", op)).Expect(200).AsArray();
        Assert.Equal(def.S("id"), plans.Single(p => p.S("isDefault") == "true").S("id"));
        (await Api.Put("/v1/platform/plans/" + def.S("id"), new
        {
            code = def.S("code"), name = def.S("name"), price = def.S("price"), isDefault = false,
        }, op)).Invalid("isDefault");
    }
}

/// <summary>The invoices: their job, Mercado Pago (a fake one), the operator's discounts, credits, refunds</summary>
[Collection("api")]
public sealed class InvoiceTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private static string Rfc3339(DateTime at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// The invoice of the first month is made 5 days before the end of the trial, due on it; then
    /// past due (still writes), read only after 7 days, with an e-mail at each step. A new due
    /// date gives the writes back; a payment by hand starts the paid month when it comes.
    /// </summary>
    [Fact]
    public async Task TheInvoiceCycleOfATrial()
    {
        var (op, _, _, _) = await Api.Operator();
        var o = await Api.SignUp("Loja Fatura");
        var end = (await Api.Get("/v1/billing/subscription", o)).Expect(200).Instant("trialEndsAt");
        await Api.Cycle(o.CompanyId, DateTime.UtcNow);
        Assert.Empty((await Api.Get("/v1/billing/invoices", o)).Expect(200).AsArray());
        await Task.WhenAll(Api.Cycle(o.CompanyId, end.AddDays(-5).AddHours(1)),
            Api.Cycle(o.CompanyId, end.AddDays(-5).AddHours(1)));
        var invoices = (await Api.Get("/v1/billing/invoices", o)).Expect(200);
        Assert.Single(invoices.AsArray());
        var inv = invoices.S("0.id");
        Assert.Equal("open", invoices.S("0.status"));
        Assert.Equal("79.90", invoices.S("0.total"));
        Assert.Equal(end, invoices.Instant("0.dueAt"));
        Assert.Equal(end, invoices.Instant("0.periodStart"));
        Assert.Equal(inv, (await Api.Get("/v1/billing/subscription", o)).Expect(200).S("openInvoice.id"));
        Assert.Equal(1, await Api.Mails(o.Email, "invoice_created"));
        // Once per month
        await Api.Cycle(o.CompanyId, end.AddDays(-4));
        Assert.Single((await Api.Get("/v1/billing/invoices", o)).Expect(200).AsArray());
        await Api.Cycle(o.CompanyId, end.AddHours(-12));
        Assert.Equal(1, await Api.Mails(o.Email, "invoice_due_soon"));
        await Api.Cycle(o.CompanyId, end.AddHours(1));
        Assert.Equal("past_due", (await Api.Get("/v1/billing/subscription", o)).Expect(200).S("status"));
        Assert.Equal(1, await Api.Mails(o.Email, "invoice_overdue"));
        (await Api.Post("/v1/colors", new { name = "Azul" }, o)).Expect(201);
        await Api.Cycle(o.CompanyId, end.AddDays(7).AddHours(1));
        Assert.Equal("read_only", (await Api.Get("/v1/billing/subscription", o)).Expect(200).S("status"));
        Assert.Equal(1, await Api.Mails(o.Email, "subscription_read_only"));
        (await Api.Post("/v1/colors", new { name = "Verde" }, o)).Problem(402, "subscription_read_only");
        // Without Mercado Pago, no payment
        (await Api.Get("/v1/billing/invoices/" + inv + "/checkout", o)).Problem(503, "billing_unavailable");
        // A new due date in the future: writes again
        (await Api.Post("/v1/platform/invoices/" + inv + "/due-date", new { dueAt = "2020-01-01T00:00:00Z" }, op)).Invalid("dueAt");
        (await Api.Post("/v1/platform/invoices/" + inv + "/due-date", new { dueAt = Rfc3339(DateTime.UtcNow.AddDays(3)) }, op)).Expect(200);
        Assert.Equal("trialing", (await Api.Get("/v1/billing/subscription", o)).Expect(200).S("status"));
        (await Api.Post("/v1/colors", new { name = "Verde" }, o)).Expect(201);
        // Paid by hand: the month starts at the end of the trial
        (await Api.Post("/v1/platform/invoices/" + inv + "/mark-paid", new { note = "" }, op)).Invalid("note");
        var paid = (await Api.Post("/v1/platform/invoices/" + inv + "/mark-paid", new { note = "Pix na conta da empresa" }, op)).Expect(200);
        Assert.Equal("paid", paid.S("status"));
        Assert.Equal("manual", paid.S("paymentMethod"));
        (await Api.Post("/v1/platform/invoices/" + inv + "/mark-paid", new { note = "de novo" }, op)).Problem(409, "invoice_not_open");
        Assert.Equal(1, await Api.Mails(o.Email, "invoice_paid"));
        await Api.Cycle(o.CompanyId, end.AddHours(1));
        var sub = (await Api.Get("/v1/billing/subscription", o)).Expect(200);
        Assert.Equal("active", sub.S("status"));
        Assert.Equal(end, sub.Instant("periodStart"));
        Assert.Equal("null", sub.S("openInvoice"));
        // The next month: its invoice 5 days before the period ends
        var next = sub.Instant("periodEnd");
        await Api.Cycle(o.CompanyId, next.AddDays(-5).AddHours(1));
        invoices = (await Api.Get("/v1/billing/invoices", o)).Expect(200);
        Assert.Equal(2, invoices.AsArray().Count);
        Assert.Equal(next, invoices.Instant("0.periodStart"));
        Assert.Equal("invoice.marked_paid",
            (await Api.Get("/v1/platform/audit?targetType=invoice&targetId=" + inv, op)).Expect(200).S("0.action"));
    }

    /// <summary>
    /// A Pix of the Checkout Transparente: its QR code (the same one while it can be paid), then
    /// the signed webhook pays the invoice and the company writes again; a card refused says why;
    /// the operator refunds in parts; a second payment of a paid invoice is refunded at once
    /// </summary>
    [Fact]
    public async Task APaymentOfMercadoPagoPaysTheInvoice()
    {
        await using var mp = await FakeMercadoPago.Start();
        await using var api = await mp.Api(fixture);
        var (op, _, _, _) = await api.Operator();
        var o = await api.SignUp("Loja Pix");
        var seller = await api.Member(o, "seller");
        await api.Exec("update subscription set trial_ends_at = now() - interval '8 days' where company_id = $1", o.CompanyId);
        await api.Cycle(o.CompanyId, DateTime.UtcNow);
        var sub = (await api.Get("/v1/billing/subscription", o)).Expect(200);
        Assert.Equal("read_only", sub.S("status"));
        var inv = sub.S("openInvoice.id");
        Assert.Equal(1, await api.Mails(o.Email, "subscription_read_only"));
        (await api.Post("/v1/colors", new { name = "Azul" }, o)).Problem(402, "subscription_read_only");
        (await api.Get("/v1/billing/invoices", seller)).Problem(403, "forbidden");
        (await api.Get("/v1/billing/invoices/" + inv + "/checkout", seller)).Problem(403, "forbidden");
        var payments = "/v1/billing/invoices/" + inv + "/payments";
        (await api.Post(payments, new { paymentMethodId = "pix" }, seller)).Problem(403, "forbidden");
        // What the Payment Brick needs
        var checkout = (await api.Get("/v1/billing/invoices/" + inv + "/checkout", o)).Expect(200);
        Assert.Equal(FakeMercadoPago.PublicKey, checkout.S("publicKey"));
        Assert.Equal("79.90", checkout.S("amount"));
        Assert.Equal(o.Email.ToLowerInvariant(), checkout.S("payerEmail"));
        Assert.Equal("null", checkout.S("pending"));
        // A card refused, and what is wrong in the request
        (await api.Post(payments, new { }, o)).Invalid("paymentMethodId");
        (await api.Post(payments, new { paymentMethodId = "visa" }, o)).Invalid("token");
        (await api.Post(payments, new { paymentMethodId = "pix", payer = new { identification = new { type = "CPF", number = "123" } } }, o))
            .Invalid("payer.identification.number");
        (await api.Post(payments, new { paymentMethodId = "visa", token = "refused-token-1" }, o)).Problem(422, "payment_rejected");
        Assert.Equal("open", (await api.Get("/v1/billing/invoices/" + inv, o)).Expect(200).S("status"));
        // The Pix: its QR code, of the total of the invoice, made once while it can be paid
        var pix = (await api.Post(payments, new { paymentMethodId = "pix" }, o)).Expect(200);
        var payment = pix.S("payment.id");
        Assert.Equal("pending", pix.S("payment.status"));
        Assert.Equal("00020126pix-" + payment, pix.S("payment.pix.qrCode"));
        Assert.Equal("open", pix.S("invoice.status"));
        var created = mp.Created[^1];
        Assert.Equal("79.90", Json.Value(created["transaction_amount"]));
        Assert.Equal(inv, created.S("external_reference"));
        Assert.Equal(o.Email.ToLowerInvariant(), created.S("payer.email"));
        Assert.NotNull(created["date_of_expiration"]);
        Assert.StartsWith("payment-", mp.Keys[^1]);
        Assert.Equal(payment, (await api.Post(payments, new { paymentMethodId = "pix" }, o)).Expect(200).S("payment.id"));
        Assert.Equal(2, mp.Created.Count);
        Assert.Equal(payment, (await api.Get("/v1/billing/invoices/" + inv + "/checkout", o)).Expect(200).S("pending.id"));
        // Not paid yet: confirm reads it, nothing changes
        var confirm = "/v1/billing/invoices/" + inv + "/confirm";
        Assert.Equal("open", (await api.Post(confirm, new { paymentId = payment }, o)).Expect(200).S("status"));
        // Paid: the webhook, signed, read from Mercado Pago, once
        mp.Approve(payment);
        (await FakeMercadoPago.Notify(api, "501", payment, "outro segredo")).Problem(401, "invalid_signature");
        (await FakeMercadoPago.Notify(api, "501", payment, FakeMercadoPago.Secret)).Expect(200);
        (await FakeMercadoPago.Notify(api, "501", payment, FakeMercadoPago.Secret)).Expect(200);
        Assert.Equal(1, await api.Scalar<long>("select count(*) from payment_event where external_id = '501'"));
        var paid = (await api.Get("/v1/billing/invoices/" + inv, o)).Expect(200);
        Assert.Equal("paid", paid.S("status"));
        Assert.Equal("pix", paid.S("paymentMethod"));
        Assert.Equal(payment, paid.S("paymentId"));
        sub = (await api.Get("/v1/billing/subscription", o)).Expect(200);
        Assert.Equal("active", sub.S("status"));
        Assert.NotEqual("null", sub.S("lastPaidAt"));
        (await api.Post("/v1/colors", new { name = "Azul" }, o)).Expect(201);
        Assert.Equal(1, await api.Mails(o.Email, "invoice_paid"));
        (await api.Get("/v1/billing/invoices/" + inv + "/checkout", o)).Problem(409, "invoice_not_open");
        (await api.Post(payments, new { paymentMethodId = "pix" }, o)).Problem(409, "invoice_not_open");
        // Another invoice's payment does not confirm this one
        mp.Pay("1002", "01a1f000-0000-7000-8000-00000000abcd", "approved", "10.00", "visa", "credit_card");
        (await api.Post(confirm, new { paymentId = "1002" }, o)).Invalid("paymentId");
        (await api.Post(confirm, new { paymentId = payment }, o)).Expect(200);
        // Refunds: a part, then the rest, by Mercado Pago
        var refund = "/v1/platform/invoices/" + inv + "/refund";
        (await api.Post(refund, new { amount = "100.00", reason = "Demais" }, op)).Invalid("amount");
        var part = (await api.Post(refund, new { amount = "30.00", reason = "Cobrança em dobro" }, op)).Expect(200);
        Assert.Equal("paid", part.S("status"));
        Assert.Equal("30.00", part.S("refunded"));
        Assert.Equal("49.90", part.S("refundable"));
        Assert.Equal("7001", part.S("refunds.0.mercadoPagoRefundId"));
        var rest = (await api.Post(refund, new { reason = "Cancelou o plano" }, op)).Expect(200);
        Assert.Equal("refunded", rest.S("status"));
        Assert.Equal(2, rest["refunds"]!.AsArray().Count);
        Assert.Equal(2, mp.Refunds.Count);
        Assert.Equal(30m, decimal.Parse(Json.Value(mp.Refunds[0]["amount"]), CultureInfo.InvariantCulture));
        Assert.Equal(49.9m, decimal.Parse(Json.Value(mp.Refunds[1]["amount"]), CultureInfo.InvariantCulture));
        (await api.Post(refund, new { reason = "De novo" }, op)).Problem(409, "invoice_not_paid");
        Assert.Equal("refunded", (await api.Get("/v1/platform/invoices?companyId=" + o.CompanyId, op)).Expect(200).S("0.status"));
        Assert.Equal("invoice.refunded", (await api.Get("/v1/platform/audit?targetType=invoice&targetId=" + inv, op)).Expect(200).S("0.action"));
        // A second payment of an invoice no longer open goes back whole
        mp.Pay("1003", inv, "approved", "79.90", "pix", "bank_transfer");
        (await FakeMercadoPago.Notify(api, "502", "1003", FakeMercadoPago.Secret)).Expect(200);
        Assert.Equal(3, mp.Refunds.Count);
        Assert.Equal("1003", mp.Refunds[2].S("payment"));
        Assert.Equal("duplicate-1003", mp.Refunds[2].S("key"));
        Assert.Equal(payment, (await api.Get("/v1/billing/invoices/" + inv, o)).Expect(200).S("paymentId"));
    }

    /// <summary>A card approved pays the invoice at once, in one installment, with the token of the Brick</summary>
    [Fact]
    public async Task ACardPaysTheInvoiceAtOnce()
    {
        await using var mp = await FakeMercadoPago.Start();
        await using var api = await mp.Api(fixture);
        var o = await api.SignUp("Loja Cartao");
        await api.Exec("update subscription set trial_ends_at = now() - interval '1 day' where company_id = $1", o.CompanyId);
        await api.Cycle(o.CompanyId, DateTime.UtcNow);
        var sub = (await api.Get("/v1/billing/subscription", o)).Expect(200);
        Assert.Equal("past_due", sub.S("status"));
        var payments = "/v1/billing/invoices/" + sub.S("openInvoice.id") + "/payments";
        // What Mercado Pago does not take is not a failure to try again
        (await api.Post(payments, new { paymentMethodId = "master", token = "approved-token-0", payer = new { email = "dono@loja.invalid" } }, o))
            .Problem(422, "payment_rejected");
        var paid = (await api.Post(payments, new
        {
            paymentMethodId = "master", token = "approved-token-1", issuerId = "25",
            payer = new { email = "financeiro@loja.test", identification = new { type = "CPF", number = "123.456.789-09" } },
        }, o)).Expect(200);
        Assert.Equal("approved", paid.S("payment.status"));
        Assert.Equal("null", paid.S("payment.pix"));
        Assert.Equal("paid", paid.S("invoice.status"));
        Assert.Equal("credit_card", paid.S("invoice.paymentMethod"));
        var created = mp.Created[^1];
        Assert.Equal("approved-token-1", created.S("token"));
        Assert.Equal("1", created.S("installments"));
        Assert.Equal("25", created.S("issuer_id"));
        Assert.Equal("financeiro@loja.test", created.S("payer.email"));
        Assert.Equal("12345678909", created.S("payer.identification.number"));
        Assert.Equal("active", (await api.Get("/v1/billing/subscription", o)).Expect(200).S("status"));
    }

    /// <summary>The discount of the operator and the credits price the open invoice; credits that cover it pay it</summary>
    [Fact]
    public async Task DiscountsAndCreditsPriceTheInvoice()
    {
        var (op, _, _, _) = await Api.Operator();
        var o = await Api.SignUp("Loja Desconto");
        var end = (await Api.Get("/v1/billing/subscription", o)).Expect(200).Instant("trialEndsAt");
        await Api.Cycle(o.CompanyId, end.AddDays(-4));
        var inv = "/v1/billing/invoices/" + (await Api.Get("/v1/billing/invoices", o)).Expect(200).S("0.id");
        var b = "/v1/platform/companies/" + o.CompanyId;
        (await Api.Put(b + "/subscription/discount", new { percent = "150", months = 1 }, op)).Invalid("percent");
        (await Api.Put(b + "/subscription/discount", new { percent = "50", months = 0 }, op)).Invalid("months");
        var detail = (await Api.Put(b + "/subscription/discount", new { percent = "50", months = 2 }, op)).Expect(200);
        Assert.Equal("50.00", detail.S("subscription.discountPercent"));
        var invoice = (await Api.Get(inv, o)).Expect(200);
        Assert.Equal("39.95", invoice.S("discount"));
        Assert.Equal("39.95", invoice.S("total"));
        (await Api.Post(b + "/credits", new { amount = "-1", reason = "x" }, op)).Invalid("amount");
        (await Api.Post(b + "/credits", new { amount = "20", reason = "" }, op)).Invalid("reason");
        (await Api.Post(b + "/credits", new { amount = "20", reason = "Indisponibilidade em novembro" }, op)).Expect(200);
        invoice = (await Api.Get(inv, o)).Expect(200);
        Assert.Equal("20.00", invoice.S("creditApplied"));
        Assert.Equal("19.95", invoice.S("total"));
        Assert.Equal("0.00", (await Api.Get("/v1/billing/subscription", o)).Expect(200).S("credit"));
        // Enough credit pays the invoice; what is left stays for the next ones
        detail = (await Api.Post(b + "/credits", new { amount = "100", reason = "Indicação" }, op)).Expect(200);
        Assert.Equal("80.05", detail.S("subscription.credit"));
        invoice = (await Api.Get(inv, o)).Expect(200);
        Assert.Equal("paid", invoice.S("status"));
        Assert.Equal("credit", invoice.S("paymentMethod"));
        Assert.Equal("0.00", invoice.S("total"));
        // Taking the discount away does not touch a paid invoice
        Assert.Equal("null", (await Api.Put(b + "/subscription/discount", new { percent = (string?)null }, op)).Expect(200).S("subscription.discountPercent"));
        Assert.Equal("0.00", (await Api.Get(inv, o)).Expect(200).S("total"));
    }

    /// <summary>A trial extended drops the invoice of its old end; the job makes the one of the new end</summary>
    [Fact]
    public async Task ExtendingTheTrialVoidsItsInvoice()
    {
        var (op, _, _, _) = await Api.Operator();
        var o = await Api.SignUp("Loja Prorroga");
        await Api.Exec("update subscription set trial_ends_at = now() - interval '2 days' where company_id = $1", o.CompanyId);
        await Api.Cycle(o.CompanyId, DateTime.UtcNow);
        Assert.Equal("past_due", (await Api.Get("/v1/billing/subscription", o)).Expect(200).S("status"));
        var old = (await Api.Get("/v1/billing/invoices", o)).Expect(200).S("0.id");
        var now = DateTime.UtcNow.AddDays(20);
        var future = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc);
        var trial = "/v1/platform/companies/" + o.CompanyId + "/subscription/trial";
        (await Api.Post(trial, new { trialEndsAt = Rfc3339(future) }, op)).Expect(200);
        var sub = (await Api.Get("/v1/billing/subscription", o)).Expect(200);
        Assert.Equal("trialing", sub.S("status"));
        Assert.Equal("null", sub.S("openInvoice"));
        Assert.Empty((await Api.Get("/v1/billing/invoices", o)).Expect(200).AsArray());
        Assert.Equal("void", (await Api.Get("/v1/platform/invoices/" + old, op)).Expect(200).S("status"));
        await Api.Cycle(o.CompanyId, future.AddDays(-1));
        var invoices = (await Api.Get("/v1/billing/invoices", o)).Expect(200);
        Assert.Single(invoices.AsArray());
        Assert.Equal(future, invoices.Instant("0.dueAt"));
        // Paid once, the trial is over
        (await Api.Post("/v1/platform/invoices/" + invoices.S("0.id") + "/mark-paid", new { note = "Boleto" }, op)).Expect(200);
        await Api.Cycle(o.CompanyId, future.AddHours(1));
        (await Api.Post(trial, new { trialEndsAt = Rfc3339(future.AddHours(48)) }, op)).Problem(409, "not_trialing");
    }

    [Fact]
    public async Task TheWebhookNeedsASigningSecret()
    {
        await using var api = await fixture.Start("MERCADOPAGO_ACCESS_TOKEN", "test-only",
            "MERCADOPAGO_API_URL", "http://127.0.0.1:1", "MERCADOPAGO_WEBHOOK_SECRET", "");
        (await FakeMercadoPago.Notify(api, "1", "1", "x")).Problem(503, "billing_unavailable");
    }

    /// <summary>Without the token of Mercado Pago, its webhook is off too</summary>
    [Fact]
    public async Task TheWebhookNeedsMercadoPago() =>
        (await FakeMercadoPago.Notify(Api, "1", "1", "x")).Problem(503, "billing_unavailable");
}
