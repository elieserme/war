using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class AnnualSeatTests(ApiFixture fixture)
{
    [Fact]
    public async Task AnnualSeatOrderRechecksQuoteAndDoesNotChangeMonthlyDeadlines()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Vagas");
        var other = await api.SignUp("Outra");
        var (op, _, _, _) = await api.Operator();
        var planId = await api.Plan(op, "Limite anual", "90.00", 2, 1);
        (await api.Post($"/v1/platform/companies/{owner.CompanyId}/subscription/plan", new { planId }, op)).Expect(200);
        var member = await api.Member(owner, "seller");
        const string root = "/v1/billing/annual-seats";
        const string access = "/v1/billing/access";
        const string quote = root + "/quote?quantity=2";
        (await api.Get(quote, member)).Expect(403);
        (await api.Get(quote, owner)).Problem(409, "annual_cycle_unavailable");
        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        await api.Scalar<int>("""
            insert into annual_seat_cycle(tenant_id,company_uuid,id,starts_on,ends_on,unit_price,created_at)
            select $1,$2,uuidv7(),d-200,d+165,365,now() from (select (now() at time zone 'America/Sao_Paulo')::date d) dates
            """, tenant, company);
        var q = (await api.Get(quote, owner)).Expect(200);
        Assert.Equal("330.00", q.S("total"));
        var request = new { operationId = Guid.NewGuid(), quantity = 2, activationDate = q.S("activationDate"),
            renewalDate = q.S("renewalDate"), annualUnitPrice = q.S("annualUnitPrice"), expectedTotal = q.S("total") };
        (await api.Post(root, request with { expectedTotal = "0.00" }, owner)).Problem(409, "seat_quote_changed");
        var replies = await Task.WhenAll(api.Post(root, request, owner), api.Post(root, request, owner));
        var invoice = replies[0].Expect(200).S("invoiceId");
        Assert.Equal(invoice, replies[1].Expect(200).S("invoiceId"));
        (await api.Post(root, request with { quantity = 1 }, owner)).Problem(409, "seat_operation_conflict");
        Assert.Empty((await api.Get(root + "/history", other)).Expect(200)["items"]!.AsArray());
        var history = (await api.Get(root + "/history", owner)).Expect(200);
        Assert.Single(history["items"]!.AsArray());
        Assert.Equal(invoice, history.S("items.0.invoiceId"));
        Assert.Equal("open", history.S("items.0.status"));
        Assert.Equal("current", (await api.Get(access, member)).Expect(200).S("status"));
        Assert.Equal(2L, await api.Scalar<long>("select sum(quantity) from seat_addon where tenant_id=$1 and company_uuid=$2",
            tenant, company));
        const string subscription = "/v1/billing/subscription";
        Assert.Equal("4", (await api.Get(subscription, owner)).Expect(200).S("plan.maxUsers"));
        var path = "/v1/platform/invoices/" + invoice;
        (await api.Post(path + "/mark-paid", new { note = "Recebido" }, op)).Expect(200);
        (await api.Post(path + "/refund", new { amount = "30.00", reason = "Estorno parcial" }, op)).Expect(200);
        history = (await api.Get(root + "/history", owner)).Expect(200);
        Assert.Equal("partially_refunded", history.S("items.0.status"));
        Assert.Equal("null", history.S("items.0.refundedAt"));
        Assert.Equal("4", (await api.Get(subscription, owner)).Expect(200).S("plan.maxUsers"));
        var roles = new[] { await api.RoleId(owner, "seller") };
        (await api.Post("/v1/users/invitations", new { email = Values.Email("extra"), roleIds = roles }, owner)).Expect(201);
        (await api.Post(path + "/refund", new { reason = "Estorno integral" }, op)).Expect(200);
        Assert.Equal("refunded", (await api.Get(root + "/history", owner)).Expect(200).S("items.0.status"));
        Assert.Equal("2", (await api.Get(subscription, owner)).Expect(200).S("plan.maxUsers"));
        (await api.Post("/v1/users/invitations", new { email = Values.Email("more"), roleIds = roles }, owner))
            .Problem(409, "plan_limit");
        Assert.Equal("current", (await api.Get(access, member)).Expect(200).S("status"));

        var another = (await api.Post(root, request with { operationId = Guid.NewGuid() }, owner)).Expect(200);
        invoice = another.S("invoiceId");
        await api.Scalar<int>("""
            update invoice set annual_seat=false,due_at=now()-interval '1 day' where tenant_id=$1 and company_uuid=$2 and id=$3
            """, tenant, company, Guid.Parse(invoice));
        Assert.Equal("grace", (await api.Get(access, owner)).Expect(200).S("status"));
        await api.Scalar<int>("""
            update invoice set due_at=now()-interval '8 days' where tenant_id=$1 and company_uuid=$2 and id=$3
            """, tenant, company, Guid.Parse(invoice));
        Assert.Equal("read_only", (await api.Get(access, owner)).Expect(200).S("status"));
        (await api.Post("/v1/stores", new { name = "Teste" }, owner)).Expect(402);
        await api.Scalar<int>("update invoice set status='paid' where tenant_id=$1 and company_uuid=$2 and id=$3",
            tenant, company, Guid.Parse(invoice));
        Assert.Equal("current", (await api.Get(access, owner)).Expect(200).S("status"));
    }
}
