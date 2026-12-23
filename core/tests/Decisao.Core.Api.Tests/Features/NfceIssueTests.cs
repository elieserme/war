using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class NfceIssueTests(ApiFixture fixture)
{
    [Fact]
    public async Task OnlyOutstandingDispatchesArePagedByDocumentWithinTheAuthorizedStore()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Fiscal");
        var store = (await api.Get("/v1/stores", owner)).Expect(200).S("0.id");
        var branch = await api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial" });
        const string root = "/v1/fiscal/establishments/";
        const string suffix = "/homologation/nfce/issues";
        var url = root + store + suffix;
        (await api.Get(url, owner)).Expect(404);
        var issuer = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei", revision = 0 };
        (await api.Put(root + store, issuer, owner)).Expect(200);
        (await api.Put(root + branch, issuer, owner)).Expect(200);
        foreach (var invalid in new[] { "", "1", "abc", Guid.NewGuid().ToString("N") })
            (await api.Get(url + "?after=" + invalid, owner)).Problem(422, "invalid_cursor");

        var unitId = (await api.Get("/v1/units?code=UN", owner)).Expect(200).S("0.id");
        var productId = await api.Create(owner, "/v1/products", new { sku = "CAF", name = "Cafe", unitId, salePrice = "10" });
        var sale = await api.Create(owner, "/v1/sales-orders", new { storeId = store, items = new[] { new { productId, quantity = "1" } } });
        // Synthetic worker states, including four rows that must never count toward the page.
        await api.Scalar<int>("""
            insert into nfce_dispatch(tenant_id,company_uuid,store_id,document_id,sale_id,access_key,
                status,code,attempts,cancel_status,cancel_code,cancel_attempts,rechecked,deleted_at)
            select tenant_id,company_uuid,store_id,('00000000-0000-7000-8000-' || lpad(n::text,12,'0'))::uuid,
                id,lpad(n::text,44,'0'),
                case when n = 1 then 'pending' when n in (2,3,8) then 'authorized'
                     when n in (5,6,7) then 'review' when n = 9 then 'rejected' else 'lookup' end,
                case when n = 7 then '500' else '217' end, 2,
                case when n = 3 then 'cancelled' when n = 8 then 'review' end,
                case when n = 8 then '999' end, case when n = 8 then 3 else 0 end, n = 6,
                case when n = 4 then now() end
            from sales_order cross join generate_series(1,105) n
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
            """, owner.CompanyId, Guid.Parse(sale));

        (await api.Get(url, await api.SignUp("Outra"))).Expect(404);
        (await api.Get(url, await api.Member(owner, "seller"))).Problem(403, "forbidden");
        var admin = await api.Member(owner, "admin");
        (await api.Put($"/v1/users/{await api.MemberId(owner, admin.Email)}",
            new { roleIds = new[] { await api.RoleId(owner, "admin") }, storeIds = new[] { branch }, status = "active" }, owner)).Expect(200);
        (await api.Get(url, admin)).Problem(403, "store_forbidden");
        Assert.Empty((await api.Get(root + branch + suffix, owner)).Expect(200)["items"]!.AsArray());
        var reply = await api.Get(url, owner);
        var first = reply.Expect(200);
        Assert.Equal("no-store", reply.Header("Cache-Control"));
        var rows = first["items"]!.AsArray();
        Assert.Equal(100, rows.Count);
        Assert.Equal(sale, rows[0].S("saleId"));
        Assert.Equal("true", rows[0].S("canRecheck"));
        Assert.All(rows.Skip(1), row => Assert.Equal("false", row.S("canRecheck")));
        Assert.Equal("authorized", rows[3].S("status"));
        Assert.Equal("review", rows[3].S("cancelStatus"));
        Assert.Equal("999", rows[3].S("cancelCode"));
        Assert.Equal("3", rows[3].S("cancelAttempts"));
        Assert.Equal("rejected", rows[4].S("status"));
        Assert.Equal("lookup", rows[5].S("status"));
        Assert.Equal("2", rows[5].S("attempts"));
        Assert.Equal(rows[^1].S("documentId"), first.S("next"));
        var last = (await api.Get(url + "?after=" + first.S("next"), owner)).Expect(200);
        Assert.Single(last["items"]!.AsArray());
        Assert.Null(last["next"]);
        Assert.Equal(Enumerable.Range(5,101).Select(n => n.ToString("D44")),
            rows.All("accessKey").Concat(last["items"].All("accessKey")));
        var exact = (await api.Get(url + "?after=" + rows[0].S("documentId"), owner)).Expect(200);
        Assert.Equal(100, exact["items"]!.AsArray().Count);
        Assert.Null(exact["next"]);
    }
}
