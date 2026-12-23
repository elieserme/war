using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class FiscalSeriesTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task CompanyAndTerminalCannotClaimEachOthersNumbers()
    {
        var owner = await Api.SignUp("Fiscal");
        var store = (await Api.Get("/v1/stores", owner)).Expect(200).S("0.id");
        var path = "/v1/fiscal/establishments/" + store;
        (await Api.Put(path, new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308",
            regime = "mei", revision = 0, stateRegistration = "123" }, owner)).Expect(200);
        var terminalId = Guid.CreateVersion7();
        (await Api.Put("/v1/sync/devices/" + terminalId, new { platform = "windows", pending = 0 }, owner)).Expect(201);
        var input = new { model = 65, series = 2, environment = "homologation", terminalId };
        var url = path + "/series";
        (await Api.Post(url, input, owner)).Expect(201);
        const string settings = "/v1/fiscal/settings";
        (await Api.Put(settings, new { nfce = new { enabled = true, series = 2 } }, owner))
            .Problem(409, "terminal_owned_series");
        (await Api.Put(settings, new { nfce = new { enabled = true, series = 1 } }, owner)).Expect(200);
        (await Api.Post(url, input with { series = 1 }, owner)).Problem(409, "series_conflict");
        var classic = (await Api.Put("/v1/fiscal/nfce-stations/" + Guid.CreateVersion7(),
            new { name = "PDV" }, owner)).Expect(201);
        Assert.Equal("3", classic.S("series"));
        (await Api.Post(url, input with { series = 3 }, owner)).Problem(409, "series_conflict");
    }

    [Fact]
    public async Task ASeriesCannotBeReassignedAfterConcurrentCreationOrRevocation()
    {
        var owner = await Api.SignUp("Fiscal");
        var other = await Api.SignUp("Outra");
        var seller = await Api.Member(owner, "seller");
        var store = (await Api.Get("/v1/stores", owner)).Expect(200).S("0.id");
        var path = "/v1/fiscal/establishments/" + store;
        var url = path + "/series";
        var device = Guid.CreateVersion7();
        var registration = "/v1/sync/devices/" + device;
        var data = new { platform = "windows", pending = 0 };
        var offline = new { model = 65, environment = "homologation", series = 889, terminalId = (Guid?)device };
        var central = offline with { terminalId = null };
        (await Api.Post(url, central, owner)).Expect(404);
        var issuer = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei",
            revision = 0, stateRegistration = "123" };
        (await Api.Put(path, issuer, owner)).Expect(200);
        (await Api.Post(url, central, seller)).Problem(403, "forbidden");
        (await Api.Post(url, central, other)).Expect(404);
        (await Api.Put(registration, data, other)).Expect(201);
        (await Api.Post(url, offline, owner)).Problem(422, "invalid_series");
        (await Api.Put(registration, data, owner)).Expect(201);
        foreach (var bad in new[] { offline with { model = 55 }, central with { model = 66 },
            central with { series = 0 }, central with { series = 890 }, central with { environment = "production" },
            offline with { terminalId = Guid.NewGuid() } })
            (await Api.Post(url, bad, owner)).Problem(422, "invalid_series");

        var writes = await Task.WhenAll(Api.Post(url, offline, owner), Api.Post(url, offline, owner));
        var id = Assert.Single(writes, r => r.Status == 201).Expect(201).S("id");
        Assert.Single(writes, r => r.Status == 409).Problem(409, "series_conflict");
        (await Api.Post(url, central, owner)).Problem(409, "series_conflict");
        var nf = (await Api.Post(url, central with { model = 55 }, owner)).Expect(201);
        (await Api.Get(url + "/" + nf.S("id") + "/offline-profile", owner)).Problem(422, "invalid_offline_series");
        var profile = (await Api.Get(path, owner)).Expect(200);
        Assert.Equal(nf.S("id"), profile.S("series.0.id"));
        Assert.Equal(id, profile.S("series.1.id"));
        Assert.Equal(device.ToString(), profile.S("series.1.terminalId"));
        Assert.Equal("0", profile.S("series.1.lastNumber"));
        var endpoint = url + "/" + id + "/offline-profile";
        (await Api.Get(endpoint, owner)).Problem(409, "certificate_required");
        (await Api.Get(endpoint, other)).Expect(404);
        var branch = await Api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial" });
        var branchPath = "/v1/fiscal/establishments/" + branch;
        (await Api.Put(branchPath, issuer, owner)).Expect(200);
        (await Api.Post(branchPath + "/series", central, owner)).Problem(409, "series_conflict");
        (await Api.Get(branchPath + "/series/" + id + "/offline-profile", owner)).Expect(404);
        var admin = await Api.Member(owner, "admin");
        (await Api.Put($"/v1/users/{await Api.MemberId(owner, admin.Email)}",
            new { roleIds = new[] { await Api.RoleId(owner, "admin") }, storeIds = new[] { branch }, status = "active" }, owner)).Expect(200);
        (await Api.Post(url, central, admin)).Problem(403, "store_forbidden");
        (await Api.Get(endpoint, admin)).Problem(403, "store_forbidden");
        (await Api.Delete(registration, owner)).Expect(204);
        (await Api.Get(endpoint, owner)).Problem(401, "device_revoked");
        (await Api.Post(url, offline with { series = 1 }, owner)).Problem(422, "invalid_series");
        (await Api.Post(url, central, owner)).Problem(409, "series_conflict");
        Assert.Equal(1L, await Api.Scalar<long>("""
            select count(*) from audit_logs where tenant_id = public.core_tenant($1)
                and company_uuid = public.core_company($1) and entity_id = $2 and entity_name = 'FiscalSeries'
            """, owner.CompanyId, id));
        Assert.Equal(1L, await Api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = public.core_tenant($1)
                and company_uuid = public.core_company($1) and entity_id = $2 and entity_type = 'FiscalSeries'
            """, owner.CompanyId, Guid.Parse(id)));
    }
}
