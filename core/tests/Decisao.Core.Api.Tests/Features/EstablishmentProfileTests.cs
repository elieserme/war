using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class EstablishmentProfileTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;
    private const string Path = "/v1/fiscal/establishments/";

    private async Task<string> Store(Session owner) =>
        (await Api.Get("/v1/stores", owner)).Expect(200).S("0.id");

    [Fact]
    public async Task RevisionsProtectTheIssuerAndAuditOnlyCommittedWrites()
    {
        var owner = await Api.SignUp("Fiscal");
        var store = await Store(owner);
        var url = Path + store;
        var input = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei",
            revision = 0, stateRegistration = " 123 ", municipalRegistration = "456", serviceProvider = "national" };
        (await Api.Get(url, owner)).Expect(404);
        (await Api.Put(url, input with { state = "ZZ" }, owner)).Problem(422, "invalid_issuer");
        (await Api.Put(url, input with { municipality = "3304557" }, owner)).Problem(422, "invalid_issuer");
        (await Api.Put(url, input with { cnpj = Values.Cnpj() }, owner)).Problem(422, "invalid_issuer");
        var created = (await Api.Put(url, input, owner)).Expect(200);
        Assert.Equal("1", created.S("revision"));
        Assert.Equal(store, created.S("storeId"));
        Assert.Equal("123", created.S("stateRegistration"));
        (await Api.Put(url, input, owner)).Problem(409, "stale_issuer");
        var branch = DocumentValidator.CnpjWithDigits(owner.CompanyId[..8] + "0002");
        (await Api.Put(url, input with { revision = 1, cnpj = branch }, owner)).Problem(409, "issuer_locked");

        var edit = new { input.cnpj, input.state, input.municipality, regime = "simples_nacional", revision = 1 };
        var writes = await Task.WhenAll(Api.Put(url, edit, owner), Api.Put(url, edit, owner));
        Assert.Single(writes, w => w.Status == 200);
        Assert.Single(writes, w => w.Status == 409).Problem(409, "stale_issuer");
        var profile = (await Api.Get(url, owner)).Expect(200);
        Assert.Equal("2", profile.S("issuer.revision"));
        Assert.Equal(edit.regime, profile.S("issuer.regime"));
        Assert.Equal("null", profile.S("issuer.serviceProvider"));
        Assert.Equal("null", profile.S("certificate"));
        Assert.Empty(profile["series"]!.AsArray());
        Assert.Equal(2L, await Api.Scalar<long>("""
            select count(*) from audit_logs where tenant_id = public.core_tenant($1)
                and company_uuid = public.core_company($1) and entity_id = $2 and entity_name = 'FiscalIssuer'
            """, owner.CompanyId, store));
        Assert.Equal(2L, await Api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = public.core_tenant($1)
                and company_uuid = public.core_company($1) and entity_id = $2 and entity_type = 'FiscalIssuer'
            """, owner.CompanyId, Guid.Parse(store)));
    }

    [Fact]
    public async Task AccessRequiresTheCurrentCompanyStoreAndFiscalPermission()
    {
        var owner = await Api.SignUp("Matriz");
        var other = await Api.SignUp("Outra");
        var store = await Store(owner);
        var branch = await Api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial" });
        var input = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei", revision = 0 };
        (await Api.Put(Path + store, input, owner)).Expect(200);
        (await Api.Get(Path + branch, owner)).Expect(404);
        (await Api.Get(Path + store, other)).Expect(404);
        (await Api.Put(Path + store, input with { cnpj = other.CompanyId }, other)).Expect(404);
        var seller = await Api.Member(owner, "seller");
        (await Api.Get(Path + store, seller)).Problem(403, "forbidden");
        (await Api.Put(Path + store, input, seller)).Problem(403, "forbidden");
        var manager = await Api.Member(owner, "manager");
        (await Api.Put($"/v1/users/{await Api.MemberId(owner, manager.Email)}",
            new { roleIds = new[] { await Api.RoleId(owner, "manager") }, storeIds = new[] { store }, status = "active" }, owner)).Expect(200);
        (await Api.Get(Path + store, manager)).Expect(200);
        (await Api.Get(Path + branch, manager)).Problem(403, "store_forbidden");
        (await Api.Put(Path + store, input with { revision = 1 }, manager)).Problem(403, "forbidden");
        (await Api.Get("/v1/fiscal/settings", owner)).Expect(200);
    }
}
