using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>/utils (04 §13) against the stubs</summary>
[Collection("api")]
public sealed class UtilTests(ApiFixture fixture)
{
    [Fact]
    public async Task TheCepIsLookedUpWithAFallback()
    {
        await using var stubs = await LookupStubs.Start();
        await using var api = await fixture.Start(stubs.Settings());
        var cep = (await api.Get("/v1/utils/cep/01310-100")).Expect(200);
        Assert.Equal("01310100", cep.S("zipCode"));
        Assert.Equal("Avenida Paulista", cep.S("street"));
        Assert.Equal("Bela Vista", cep.S("district"));
        Assert.Equal("São Paulo", cep.S("city"));
        Assert.Equal("3550308", cep.S("cityIbgeCode"));
        Assert.Equal("SP", cep.S("state"));
        // BrasilAPI fails: ViaCEP answers
        cep = (await api.Get("/v1/utils/cep/99999999")).Expect(200);
        Assert.Equal("99999999", cep.S("zipCode"));
        Assert.Equal("Curitiba", cep.S("city"));
        Assert.Equal("4106902", cep.S("cityIbgeCode"));
        (await api.Get("/v1/utils/cep/00000000")).Problem(404, "not_found");
        Assert.Equal("CEP deve ter 8 dígitos.", (string?)(await api.Get("/v1/utils/cep/123")).Expect(422)["errors"]!["cep"]![0]);
    }

    [Fact]
    public async Task TheCnpjIsLookedUpAndCached()
    {
        await using var stubs = await LookupStubs.Start();
        await using var api = await fixture.Start(stubs.Settings());
        for (var i = 0; i < 2; i++)
        {
            var cnpj = (await api.Get("/v1/utils/cnpj/19131243000197")).Expect(200);
            Assert.Equal("EMPRESA TESTE LTDA", cnpj.S("legalName"));
            Assert.Equal("TESTE", cnpj.S("tradeName"));
            Assert.Equal("ATIVA", cnpj.S("status"));
            Assert.Equal("2013-10-03", cnpj.S("openedAt"));
            Assert.Equal("9430800", cnpj.S("cnae.code"));
            Assert.Equal("1123456789", cnpj.S("phone"));
            Assert.Equal("AVENIDA PAULISTA", cnpj.S("address.street"));
            Assert.Equal("3550308", cnpj.S("address.cityIbgeCode"));
            Assert.Null(cnpj["email"]);
        }
        Assert.Equal(1, stubs.CnpjCalls);
        (await api.Get("/v1/utils/cnpj/11222333000181")).Problem(404, "not_found");
        (await api.Get("/v1/utils/cnpj/11111111111111")).Invalid("cnpj");
    }

    [Fact]
    public async Task CitiesAndBanksNeedASession()
    {
        await using var stubs = await LookupStubs.Start();
        await using var api = await fixture.Start(stubs.Settings());
        (await api.Get("/v1/utils/banks")).Expect(401);
        (await api.Get("/v1/utils/ibge/cities?state=AC")).Expect(401);
        var owner = await api.SignUp("Loja A");
        var cities = (await api.Get("/v1/utils/ibge/cities?state=ac", owner)).Expect(200);
        Assert.Equal(["Acrelândia", "Rio Branco"], cities.All("name"));
        Assert.Equal("1200401", (string?)cities[1]!["ibgeCode"]);
        (await api.Get("/v1/utils/ibge/cities?state=XX", owner)).Invalid("state");
        var banks = (await api.Get("/v1/utils/banks", owner)).Expect(200);
        Assert.Equal(["001", "104"], banks.All("code"));
        Assert.Equal("Banco do Brasil S.A.", (string?)banks[0]!["fullName"]);
    }

    [Fact]
    public async Task LookupsAreOffWhenDisabledOrDown()
    {
        (await fixture.Api.Get("/v1/utils/cep/01310100")).Problem(503, "lookups_disabled");
        // Nothing answers at that address
        await using var api = await fixture.Start("EXTERNAL_LOOKUPS_ENABLED", "true", "BRASILAPI_URL", "http://127.0.0.1:9/x");
        (await api.Get("/v1/utils/cnpj/19131243000197")).Problem(503, "lookup_unavailable");
    }
}
