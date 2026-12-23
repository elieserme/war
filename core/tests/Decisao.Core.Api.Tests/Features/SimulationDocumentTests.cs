using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class SimulationDocumentTests(ApiFixture fixture)
{
    [Fact]
    public async Task LatestLocalDocumentsUseIssueTimeThenIdAndStayWithinTheSelectedStore()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Fiscal");
        var store = (await api.Get("/v1/stores", owner)).Expect(200).S("0.id");
        var branch = await api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial" });
        const string root = "/v1/fiscal/establishments/";
        const string suffix = "/simulation/documents";
        var docs = root + store + suffix;
        (await api.Get(docs, owner)).Expect(404);
        var issuer = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei", stateRegistration = "123", revision = 0 };
        (await api.Put(root + store, issuer, owner)).Expect(200);
        (await api.Put(root + branch, issuer, owner)).Expect(200);
        var terminal = Guid.CreateVersion7();
        (await api.Put("/v1/sync/devices/" + terminal, new { platform = "windows", pending = 0 }, owner)).Expect(201);
        var series = (await api.Post(root + store + "/series", new
            { model = 65, environment = "homologation", series = 17, terminalId = terminal }, owner)).Expect(201).S("id");
        var unitId = (await api.Get("/v1/units?code=UN", owner)).Expect(200).S("0.id");
        var productId = await api.Create(owner, "/v1/products", new { sku = "CAF", name = "Cafe", unitId, salePrice = "10" });
        var sales = new Guid[102];
        for (int i = 0; i < sales.Length; i++)
            sales[i] = Guid.Parse(await api.Create(owner, "/v1/sales-orders",
                new { storeId = store, items = new[] { new { productId, quantity = "1" } } }));

        // Reverse arrival order and tie pairs of issue times. Listing must not open the synthetic bodies.
        await api.Scalar<int>("""
            insert into nfce_contingency(tenant_id,company_uuid,store_id,id,sale_id,series_id,terminal_id,
                number,issued_at,digest,request_hash,body,created_by,created_at,deleted_at)
            select tenant_id,company_uuid,store_id,('00000000-0000-7000-8000-' || lpad(n::text,12,'0'))::uuid,
                id,$3,$4,n,now() + (n / 2) * interval '1 second',repeat('A',64),repeat('B',64),
                decode(repeat('00',32),'hex'),created_by,now() - n * interval '1 second',
                case when n = 102 then now() end
            from sales_order join unnest($2::uuid[]) with ordinality as ids(sale,n) on id = sale
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
            """, owner.CompanyId, sales, Guid.Parse(series), terminal);
        var list = (await api.Get(docs, owner)).Expect(200);
        Assert.Equal(Enumerable.Range(2,100).Reverse().Select(n => n.ToString()), list.All("number"));
        var xml = "/" + list.S("0.id") + "/xml";
        Assert.Empty((await api.Get(root + branch + suffix, owner)).Expect(200).AsArray());
        (await api.Get(root + branch + suffix + xml, owner)).Expect(404);
        var admin = await api.Member(owner, "admin");
        (await api.Put($"/v1/users/{await api.MemberId(owner, admin.Email)}",
            new { roleIds = new[] { await api.RoleId(owner, "admin") }, storeIds = new[] { branch }, status = "active" }, owner)).Expect(200);
        (await api.Get(docs, admin)).Problem(403, "store_forbidden");
        (await api.Get(docs + xml, admin)).Problem(403, "store_forbidden");
    }
}
