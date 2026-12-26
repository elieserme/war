using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The partners of the platform, their commissions and payouts, the dashboard and the reports (10 §3.5, §4.2)</summary>
[Collection("api")]
public sealed partial class PlatformPartnersTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    /// <summary>Signs in a partner's account (its second factor set up)</summary>
    private async Task<Session> PartnerSession(Session op, string partner, string address)
    {
        (await Api.Post("/v1/platform/accounts",
            new { email = address, name = "Contadora", password = TestApi.Password, role = "partner", partnerId = partner }, op)).Expect(201);
        var first = (await Api.Post("/v1/platform/auth/signin", new { email = address, password = TestApi.Password })).Expect(200);
        var auth = (await Api.Post("/v1/platform/auth/verify",
            new { challenge = first.S("challenge"), code = Platform.Code(first.S("secret"), Platform.Step(DateTime.UtcNow)) })).Expect(200);
        return new Session(auth.S("accessToken"), auth.S("refreshToken"), address, "", auth);
    }

    /// <summary>The first invoice of the company, made 5 days before the trial ends</summary>
    private async Task<string> OpenInvoice(Session o)
    {
        var end = (await Api.Get("/v1/billing/subscription", o)).Expect(200).Instant("trialEndsAt");
        await Api.Cycle(o.CompanyId, end.AddDays(-5).AddHours(1));
        return (await Api.Get("/v1/billing/invoices", o)).Expect(200)[0].S("id");
    }

    private async Task<Session> SignUp(string tradeName, string? referral)
    {
        var address = Values.Email("indicada");
        var body = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(Values.SignUpBody(address, Values.Cnpj(), tradeName)))!;
        body["referralCode"] = referral;
        return TestApi.SessionOf((await Api.Post("/v1/auth/signup", body)).Expect(201), address);
    }

    [Fact]
    public async Task APartnerEarnsOnTheInvoicesOfItsCompanies()
    {
        var (op, _, _, _) = await Api.Operator();
        // The register: checked; the code made from the name when not given, unique
        (await Api.Post("/v1/platform/partners", new { name = " ", commissionPercent = "101" }, op)).Invalid("name");
        (await Api.Post("/v1/platform/partners", new { name = "X", commissionPercent = "101" }, op)).Invalid("commissionPercent");
        (await Api.Post("/v1/platform/partners", new { name = "X", document = "123" }, op)).Invalid("document");
        (await Api.Post("/v1/platform/partners", new { name = "X", referralCode = "a b" }, op)).Invalid("referralCode");
        var made = (await Api.Post("/v1/platform/partners", new { name = "Conta Certa Contabilidade", kind = "accountant" }, op)).Expect(201);
        Assert.Matches("^CONTA-[0-9]{4}$", made.S("referralCode"));
        var code = "ANA-" + Values.Unique().ToUpperInvariant();
        var partner = (await Api.Post("/v1/platform/partners", new
        {
            name = "Ana Contadora", kind = "accountant", referralCode = code.ToLowerInvariant(), commissionPercent = "20", commissionMonths = 12,
            email = "Ana@Contas.com", pixKey = "ana@contas.com", notes = "Indicada pelo comercial",
        }, op)).Expect(201);
        var id = partner.S("id");
        Assert.Equal(code, partner.S("referralCode"));
        Assert.Equal("20.00", partner.S("commissionPercent"));
        Assert.Equal("ana@contas.com", partner.S("email"));
        (await Api.Post("/v1/platform/partners", new { name = "Outra", referralCode = code }, op)).Problem(409, "referral_code_taken");
        // The signup with the code links the company; an unknown code is ignored
        var o = await SignUp("Loja Indicada", $" {code.ToLowerInvariant()} ");
        var other = await SignUp("Loja Sem Parceiro", "NINGUEM");
        Assert.Equal("Ana Contadora", (await Api.Get($"/v1/platform/companies/{o.CompanyId}", op)).Expect(200).S("partner.name"));
        Assert.Null((await Api.Get($"/v1/platform/companies/{other.CompanyId}", op)).Expect(200)["partner"]);
        Assert.Equal(o.CompanyId, (await Api.Get($"/v1/platform/companies?partnerId={id}", op)).Expect(200)[0].S("id"));
        // Paid: 20% of what was paid
        var inv = await OpenInvoice(o);
        Assert.Equal("79.90", (await Api.Get($"/v1/billing/invoices/{inv}", o)).Expect(200).S("total"));
        (await Api.Post($"/v1/platform/invoices/{inv}/mark-paid", new { note = "Pix" }, op)).Expect(200);
        var commissions = (await Api.Get($"/v1/platform/partners/{id}/commissions", op)).Expect(200);
        Assert.Single(commissions.AsArray());
        Assert.Equal("15.98", commissions[0].S("amount"));
        Assert.Equal("79.90", commissions[0].S("base"));
        Assert.Equal("Loja Indicada", commissions[0].S("companyName"));
        // A refund takes back the same share of it
        (await Api.Post($"/v1/platform/invoices/{inv}/refund", new { amount = "39.95", reason = "Metade" }, op)).Expect(200);
        commissions = (await Api.Get($"/v1/platform/partners/{id}/commissions", op)).Expect(200);
        Assert.Equal(2, commissions.AsArray().Count);
        Assert.Equal("-7.99", commissions[0].S("amount"));
        var got = (await Api.Get($"/v1/platform/partners/{id}", op)).Expect(200);
        Assert.Equal("7.99", got.S("balance"));
        Assert.Equal("1", got.S("companies"));
        // Out of the term (commission_months from the link): nothing
        var late = await Api.SignUp("Loja Antiga");
        (await Api.Put($"/v1/platform/companies/{late.CompanyId}/partner", new { partnerId = id }, op)).Expect(204);
        await Api.Exec("update subscription set partner_since = now() - interval '13 months' where company_id = $1", late.CompanyId);
        var lateInvoice = await OpenInvoice(late);
        (await Api.Post($"/v1/platform/invoices/{lateInvoice}/mark-paid", new { note = "Pix" }, op)).Expect(200);
        Assert.Equal(2, (await Api.Get($"/v1/platform/partners/{id}/commissions", op)).Expect(200).AsArray().Count);
        // The operator links, changes and takes off the partner (audited); only an active one
        (await Api.Put($"/v1/platform/companies/{other.CompanyId}/partner", new { partnerId = Values.UuidV7() }, op)).Invalid("partnerId");
        (await Api.Put($"/v1/platform/companies/{other.CompanyId}/partner", new { partnerId = id }, op)).Expect(204);
        (await Api.Put($"/v1/platform/companies/{other.CompanyId}/partner", new { partnerId = (string?)null }, op)).Expect(204);
        Assert.Null((await Api.Get($"/v1/platform/companies/{other.CompanyId}", op)).Expect(200)["partner"]);
        Assert.Equal(2L, await Api.Scalar<long>("select count(*) from platform_audit where action = 'company.partner' and target_id = $1",
            other.CompanyId));
        // The partner's portal: its own, without the operator's notes; nothing of the operator's
        var portal = await PartnerSession(op, id, Values.Email("ana"));
        (await Api.Get("/v1/platform/access-audit", portal)).Problem(403, "forbidden");
        (await Api.Post("/v1/platform/auth/reset-factor", new { }, portal)).Problem(403, "forbidden");
        var me = (await Api.Get("/v1/platform/partner", portal)).Expect(200);
        Assert.Equal(code, me.S("referralCode"));
        Assert.Null(me["notes"]);
        Assert.Equal(2, (await Api.Get("/v1/platform/partner/companies", portal)).Expect(200).AsArray().Count);
        Assert.Equal("-7.99", (await Api.Get("/v1/platform/partner/commissions?unpaid=true", portal)).Expect(200)[0].S("amount"));
        (await Api.Get("/v1/platform/companies", portal)).Problem(403, "forbidden");
        (await Api.Get("/v1/platform/plans", portal)).Problem(403, "forbidden");
        (await Api.Post("/v1/platform/plans", new { code = "test", name = "Teste", price = "1" }, portal)).Problem(403, "forbidden");
        (await Api.Get("/v1/platform/companies/" + o.CompanyId, portal)).Problem(403, "forbidden");
        (await Api.Post($"/v1/platform/companies/{o.CompanyId}/block", new { reason = "Teste" }, portal)).Problem(403, "forbidden");
        (await Api.Get("/v1/platform/users", portal)).Problem(403, "forbidden");
        (await Api.Post($"/v1/platform/users/{o.UserId()}/signout", null, portal)).Problem(403, "forbidden");
        (await Api.Get("/v1/platform/partners", portal)).Problem(403, "forbidden");
        (await Api.Get("/v1/platform/partner", op)).Problem(403, "forbidden");
        (await Api.Post("/v1/platform/accounts", new { email = Values.Email("x"), name = "X", password = TestApi.Password, role = "partner" }, op))
            .Invalid("partnerId");
        // The payout settles the whole balance; then nothing is left to pay
        (await Api.Post($"/v1/platform/partners/{id}/payouts", new { method = "" }, op)).Invalid("method");
        var payout = (await Api.Post($"/v1/platform/partners/{id}/payouts", new { method = "pix", reference = "E123" }, op)).Expect(201);
        Assert.Equal("7.99", payout.S("amount"));
        Assert.Equal("2", payout.S("commissions"));
        (await Api.Post($"/v1/platform/partners/{id}/payouts", new { method = "pix" }, op)).Problem(409, "nothing_to_pay");
        Assert.Equal("0.00", (await Api.Get($"/v1/platform/partners/{id}", op)).Expect(200).S("balance"));
        Assert.Empty((await Api.Get("/v1/platform/partner/commissions?unpaid=true", portal)).Expect(200).AsArray());
        Assert.Equal("7.99", (await Api.Get("/v1/platform/partner/payouts", portal)).Expect(200)[0].S("amount"));
        // An inactive partner earns nothing more, and its code links no one
        var changed = (await Api.Get($"/v1/platform/partners/{id}", op)).Expect(200).DeepClone();
        changed["status"] = "inactive";
        (await Api.Put($"/v1/platform/partners/{id}", changed, op)).Expect(200);
        var tarde = await SignUp("Loja Tarde", code);
        Assert.Null((await Api.Get($"/v1/platform/companies/{tarde.CompanyId}", op)).Expect(200)["partner"]);
    }

    private static decimal Num(JsonNode node, string path) => decimal.Parse(node.S(path), CultureInfo.InvariantCulture);

    private static JsonNode RowOf(JsonNode report, string key, string value) =>
        report["rows"]!.AsArray().First(r => r.S(key) == value)!;

    /// <summary>
    /// The dashboard and the reports add up what the test does (the database is shared by the
    /// tests: the dashboard is compared before and after), and the reports go out as CSV
    /// </summary>
    [Fact]
    public async Task ThePlatformDashboardAndReportsAddUp()
    {
        var (op, _, _, _) = await Api.Operator();
        (await Api.Get("/v1/platform/dashboard?month=2026-13", op)).Invalid("month");
        var before = (await Api.Get("/v1/platform/dashboard", op)).Expect(200);
        var month = before.S("month");
        var planName = "Painel " + Values.Unique();
        var plan = await Api.Plan(op, planName, "100.00", null, null);
        var partnerName = "Parceira do Painel " + Values.Unique();
        var partner = (await Api.Post("/v1/platform/partners", new { name = partnerName, commissionPercent = "10" }, op)).Expect(201);
        // A: referred, paid 100.00, then 20.00 refunded
        var a = await SignUp("Loja Painel A", partner.S("referralCode"));
        (await Api.Post($"/v1/platform/companies/{a.CompanyId}/subscription/plan", new { planId = plan }, op)).Expect(200);
        var paid = await OpenInvoice(a);
        Assert.Equal("100.00", (await Api.Get($"/v1/billing/invoices/{paid}", a)).Expect(200).S("total"));
        (await Api.Post($"/v1/platform/invoices/{paid}/mark-paid", new { note = "Pix" }, op)).Expect(200);
        (await Api.Post($"/v1/platform/invoices/{paid}/refund", new { amount = "20.00", reason = "Ajuste" }, op)).Expect(200);
        // B: half price, its invoice 3 days overdue
        var b = await Api.SignUp("Loja Painel B");
        (await Api.Post($"/v1/platform/companies/{b.CompanyId}/subscription/plan", new { planId = plan }, op)).Expect(200);
        (await Api.Put($"/v1/platform/companies/{b.CompanyId}/subscription/discount", new { percent = "50", months = 3 }, op)).Expect(200);
        var late = await OpenInvoice(b);
        // Three calendar days ago in São Paulo, whatever the hour of the run (the report counts calendar days)
        await Api.Exec("""
            update invoice set due_at = (date_trunc('day', now() at time zone 'America/Sao_Paulo') - interval '3 days' + interval '1 minute')
                at time zone 'America/Sao_Paulo' where id = $1
            """, Guid.Parse(late));
        await Api.Exec("update subscription set status = 'past_due' where company_id = $1", b.CompanyId);
        // C: in its trial; D: deleted by the retention
        await Api.SignUp("Loja Painel C");
        var deleted = Values.Cnpj();
        await Api.Exec("""
            insert into company_deletion (company_id, deleted_at, trade_name, users_left, files_deleted)
            values ($1, now(), 'Loja Excluída', 0, 0)
            """, deleted);

        var after = (await Api.Get("/v1/platform/dashboard", op)).Expect(200);
        Assert.Equal(month, after.S("month"));
        string Delta(string path) => (Num(after, path) - Num(before, path)).ToString("0.00", CultureInfo.InvariantCulture);
        // The other tests of the collection do not run at the same time: the difference is this test's
        Assert.Equal("3.00", Delta("companies.total"));
        // A paid ahead in its trial: still trialing, but paying
        Assert.Equal("2.00", Delta("companies.trialing"));
        Assert.Equal("0.00", Delta("companies.active"));
        Assert.Equal("1.00", Delta("companies.pastDue"));
        Assert.Equal("150.00", Delta("mrr"));
        Assert.Equal("2.00", Delta("payingCompanies"));
        Assert.Equal("100.00", Delta("revenue.received"));
        Assert.Equal("20.00", Delta("revenue.refunded"));
        Assert.Equal("80.00", Delta("revenue.net"));
        Assert.Equal("8.00", Delta("revenue.commissions"));
        Assert.Equal("3.00", Delta("signups"));
        Assert.Equal("1.00", Delta("cancellations"));
        Assert.Equal("1.00", Delta("overdue.companies"));
        Assert.Equal("50.00", Delta("overdue.amount"));

        // The reports
        (await Api.Get("/v1/platform/reports/nenhum", op)).Problem(404, "not_found");
        (await Api.Get("/v1/platform/reports/revenue?from=2026-1", op)).Invalid("from");
        (await Api.Get("/v1/platform/reports/revenue?from=2026-06&to=2026-01", op)).Invalid("from");
        (await Api.Get("/v1/platform/reports/revenue?from=2020-01&to=2026-01", op)).Invalid("from");
        var plans = (await Api.Get("/v1/platform/reports/plans", op)).Expect(200);
        var row = RowOf(plans, "plan", planName);
        Assert.Equal("2", row.S("paying"));
        Assert.Equal("0", row.S("trialing"));
        Assert.Equal("150.00", row.S("mrr"));
        Assert.Equal("100.00", row.S("received"));
        Assert.NotNull(plans["totals"]);
        row = RowOf((await Api.Get("/v1/platform/reports/partners", op)).Expect(200), "partner", partnerName);
        Assert.Equal("1", row.S("companies"));
        Assert.Equal("80.00", row.S("revenue"));
        Assert.Equal("8.00", row.S("commissions"));
        Assert.Equal("8.00", row.S("balance"));
        Assert.Equal("0.00", row.S("paidOut"));
        var overdue = (await Api.Get("/v1/platform/reports/overdue", op)).Expect(200);
        row = RowOf(overdue, "cnpj", b.CompanyId);
        Assert.Equal("50.00", row.S("total"));
        Assert.Equal("3", row.S("days"));
        Assert.Equal("past_due", row.S("subscriptionStatus"));
        Assert.Null(overdue["from"]);
        var cancellations = (await Api.Get("/v1/platform/reports/cancellations", op)).Expect(200);
        Assert.Equal("Excluída por inatividade", RowOf(cancellations, "cnpj", deleted).S("kind"));
        var revenue = (await Api.Get($"/v1/platform/reports/revenue?from={month}&to={month}", op)).Expect(200);
        Assert.Single(revenue["rows"]!.AsArray());
        Assert.Equal(month, revenue.S("rows.0.month"));
        Assert.True(Num(revenue, "rows.0.received") >= 100m);
        var twelve = (await Api.Get("/v1/platform/reports/mrr", op)).Expect(200);
        Assert.Equal(12, twelve["rows"]!.AsArray().Count);
        Assert.Equal(month, twelve.S("to"));
        // As CSV: pt-BR decimals, the total line
        var csv = await Api.Get("/v1/platform/reports/plans?format=csv", op);
        Assert.Equal(200, csv.Status);
        Assert.StartsWith("text/csv", csv.ContentType);
        Assert.Contains("Plano;Preço;Em teste;Pagantes;Só leitura;MRR;Recebido no período", csv.Text);
        Assert.Contains(";100,00;0;2;0;150,00;100,00\r\n", csv.Text);
        Assert.Contains("\r\nTotal;", csv.Text);
        // Only the operators
        var portal = await PartnerSession(op, partner.S("id"), Values.Email("painel"));
        (await Api.Get("/v1/platform/dashboard", portal)).Problem(403, "forbidden");
        (await Api.Get("/v1/platform/reports/plans", portal)).Problem(403, "forbidden");
    }
}
