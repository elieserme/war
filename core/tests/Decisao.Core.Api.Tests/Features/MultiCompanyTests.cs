using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class MultiCompanyTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private static object Company(string cnpj) => new { cnpj, legalName = "Empresa", tradeName = "Filial" };

    private async Task<Session> Switch(Session current, string id) =>
        TestApi.SessionOf((await Api.Post("/v1/auth/switch-tenant", new { tenantId = id }, current)).Expect(200), current.Email);

    [Fact]
    public async Task EachCompanyKeepsItsOwnCreationGeneration()
    {
        var owner = await Api.SignUp("Principal");
        var (op, _, _, _) = await Api.Operator();
        await using var restored = await fixture.Start("SYNC_GENERATION", "restored");
        var sibling = Values.Cnpj();
        var managed = Values.Cnpj();
        (await restored.Post("/v1/companies", Company(sibling), owner)).Expect(201);
        (await restored.Post($"/v1/platform/companies/{owner.CompanyId}/group", Company(managed), op)).Expect(201);
        var tenant = await Api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        Task<string?> Generation(string id) => Api.Scalar<string>(
            "select sync_generation from company where tenant_id = $1 and id = $2 and deleted_at is null", tenant, id);
        Assert.Equal("", await Generation(owner.CompanyId));
        Assert.Equal("restored", await Generation(sibling));
        Assert.Equal("restored", await Generation(managed));
    }

    [Fact]
    public async Task SessionReportsOnlyAvailableStoresOfTheSelectedCompany()
    {
        var owner = await Api.SignUp("Principal");
        var first = Assert.Single(owner.Auth["stores"]!.AsArray())!.ToString();
        var second = await Api.Create(owner, "/v1/stores", new { name = "Outra" });
        var manager = await Api.Member(owner, "manager");
        (await Api.Put($"/v1/users/{await Api.MemberId(owner, manager.Email)}",
            new { roleIds = new[] { await Api.RoleId(owner, "manager") }, storeIds = new[] { second }, status = "active" }, owner)).Expect(200);
        var restricted = (await Api.Get("/v1/auth/me", manager)).Expect(200);
        Assert.Equal(second, Assert.Single(restricted["stores"]!.AsArray())!.ToString());

        var id = Values.Cnpj();
        (await Api.Post("/v1/companies", Company(id), owner)).Expect(201);
        var sibling = await Switch(owner, id);
        var store = (await Api.Get("/v1/stores", sibling)).Expect(200)[0].S("id");
        Assert.NotEqual(first, store);
        Assert.Equal(store, Assert.Single(sibling.Auth["stores"]!.AsArray())!.ToString());
        var me = (await Api.Get("/v1/auth/me", sibling)).Expect(200);
        Assert.Equal(store, Assert.Single(me["stores"]!.AsArray())!.ToString());
        var back = await Switch(sibling, owner.CompanyId);
        Assert.Equal(new[] { first, second }.Order(), back.Auth["stores"]!.AsArray().Select(x => x!.ToString()).Order());
    }

    [Fact]
    public async Task CompaniesShareSubscriptionButNotAccessDataOrSync()
    {
        var owner = await Api.SignUp("Matriz");
        var unrelated = await Api.SignUp("Terceira");
        var sibling = Values.Cnpj();
        var tenant = await Api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var color = new { name = "Green", rgb = "#0f0" };
        var first = await Api.Create(owner, "/v1/colors", color);
        var original = (await Api.Get("/v1/sync/changes?limit=100", owner)).Expect(200);
        var created = (await Api.Post("/v1/companies", new
        {
            cnpj = sibling, legalName = "Empresa", tradeName = "Filial",
            tenantId = await Api.Scalar<Guid>("select public.core_tenant($1)", unrelated.CompanyId)
        }, owner)).Expect(201);
        Assert.Equal(sibling, created.S("tenantId"));
        Assert.Equal(tenant, await Api.Scalar<Guid>("select public.core_tenant($1)", sibling));
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from subscription where tenant_id = $1", tenant));
        (await Api.Post("/v1/companies", Company(sibling), owner)).Problem(409, "company_already_registered");
        (await Api.Post("/v1/auth/switch-tenant", new { tenantId = sibling }, unrelated)).Expect(403);
        var me = (await Api.Get("/v1/auth/me", owner)).Expect(200);
        Assert.Equal(owner.CompanyId, me.S("company.id"));
        Assert.Contains(sibling, me["companies"].All("tenantId"));

        var active = await Switch(owner, sibling);
        Assert.Equal(sibling, active.CompanyId);
        (await Api.Get("/v1/auth/me", owner)).Expect(401);
        (await Api.Get("/v1/colors/" + first, active)).Expect(404);
        (await Api.Post("/v1/companies", Company(Values.Cnpj()), active)).Expect(403);
        var second = await Api.Create(active, "/v1/colors", color);
        var otherFeed = (await Api.Get("/v1/sync/changes?limit=100", active)).Expect(200);
        Assert.NotEqual(original.S("scope"), otherFeed.S("scope"));
        (await Api.Get("/v1/sync/changes?since=" + Uri.EscapeDataString(original.S("cursor")), active)).Problem(410, "sync_reset");
        Assert.DoesNotContain(first, otherFeed.ToJsonString());
        var sub = (await Api.Get("/v1/billing/subscription", active)).Expect(200);
        Assert.Equal("1", sub.S("usage.users"));
        Assert.Equal("2", sub.S("usage.stores"));
        Assert.Equal("D01", (await Api.Get("/v1/warehouses", active)).Expect(200)[0].S("code"));
        var back = await Switch(active, owner.CompanyId);
        (await Api.Get("/v1/colors/" + first, back)).Expect(200);
        (await Api.Get("/v1/colors/" + second, back)).Expect(404);
        Assert.Equal(2L, await Api.Scalar<long>("""
            select count(distinct company_uuid) from audit_logs
            where tenant_id = $1 and entity_name = 'Color' and entity_id in ($2, $3) and user_id = $4
            """, tenant, first, second, Guid.Parse(owner.UserId())));
    }

    [Fact]
    public async Task OnlyOwnerCanUseTheLastStoreSlotOnce()
    {
        var owner = await Api.SignUp("Principal");
        var member = await Api.Member(owner, "seller");
        (await Api.Post("/v1/companies", Company(Values.Cnpj()), member)).Expect(403);
        var (op, _, _, _) = await Api.Operator();
        var plan = await Api.Plan(op, "Duas", "100.00", 2, 2);
        (await Api.Post($"/v1/platform/companies/{owner.CompanyId}/subscription/plan", new { planId = plan }, op)).Expect(200);
        var groupPath = $"/v1/platform/companies/{owner.CompanyId}/group";
        Assert.Equal("true", (await Api.Get(groupPath, op)).Expect(200).S("canCreate"));
        Assert.Equal("true", (await Api.Get("/v1/companies", owner)).Expect(200).S("canCreate"));
        var results = await Task.WhenAll(Enumerable.Range(0, 2)
            .Select(_ => Api.Post("/v1/companies", Company(Values.Cnpj()), owner)));
        var sibling = results.Single(r => r.Status == 201).Expect(201).S("tenantId");
        results.Single(r => r.Status == 409).Problem(409, "plan_limit");
        Assert.Equal("false", (await Api.Get(groupPath, op)).Expect(200).S("canCreate"));
        Assert.Equal("false", (await Api.Get("/v1/companies", owner)).Expect(200).S("canCreate"));
        var detail = (await Api.Get("/v1/platform/companies/" + sibling, op)).Expect(200);
        Assert.Equal(sibling, detail.S("id"));
        Assert.Equal("2", detail.S("subscription.usage.stores"));
        Assert.Equal("2", detail.S("subscription.usage.users"));
        (await Api.Post("/v1/auth/switch-tenant", new { tenantId = sibling }, member)).Expect(403);
        var active = await Switch(owner, sibling);
        var seller = await Api.RoleId(active, "seller");
        (await Api.Post("/v1/users/invitations", new { email = member.Email, roleIds = new[] { seller } }, active)).Expect(201);
        (await Api.Post("/v1/users/invitations", new { email = Values.Email("extra"), roleIds = new[] { seller } }, active))
            .Problem(409, "plan_limit");
        (await Api.Post("/v1/stores", new { name = "Outra" }, active)).Problem(409, "plan_limit");
        await Api.Exec("update subscription set status = 'read_only' where company_id = $1", owner.CompanyId);
        (await Api.Post("/v1/colors", new { name = "Green", rgb = "#0f0" }, active)).Expect(402);
    }

    [Fact]
    public async Task OperatorCanAddOnlyToTheBillingCompanyAndOwnerCanManageItsNames()
    {
        var owner = await Api.SignUp("Principal");
        var other = await Api.SignUp("Fora");
        var member = await Api.Member(owner, "seller");
        var (op, _, _, _) = await Api.Operator();
        var path = $"/v1/platform/companies/{owner.CompanyId}/group";
        var id = Values.Cnpj();
        (await Api.Post(path, Company(id), owner)).Expect(401);
        (await Api.Post(path, Company(id), op)).Expect(201);
        var group = (await Api.Get(path, op)).Expect(200);
        Assert.Equal([owner.CompanyId, id], group["companies"].All("id"));
        Assert.DoesNotContain(other.CompanyId, group.ToJsonString());
        (await Api.Post($"/v1/platform/companies/{id}/group", Company(Values.Cnpj()), op)).Expect(409);
        Assert.Equal([owner.CompanyId], (await Api.Get("/v1/companies", member)).Expect(200)["companies"].All("id"));
        Assert.Equal("true", (await Api.Get("/v1/companies", owner)).Expect(200).S("canCreate"));
        var active = await Switch(owner, id);
        var names = new { legalName = "Nova Ltda", tradeName = "Nova" };
        (await Api.Patch("/v1/companies/current/names", names, member)).Expect(403);
        (await Api.Patch("/v1/companies/current/names", names, active)).Expect(204);
        var updated = (await Api.Get("/v1/companies", active)).Expect(200);
        Assert.Equal("false", updated.S("canCreate"));
        Assert.Equal(["Principal", "Nova"], updated["companies"].All("tradeName"));
    }
}
