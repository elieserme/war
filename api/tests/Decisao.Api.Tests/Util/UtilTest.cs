using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Util;

// /utils (04 §13) against LookupStubs, and /enums
public sealed class UtilTest(ApiFactory factory) : ApiTest(factory)
{
    [Fact]
    public async Task TheCepIsLookedUpWithAFallback()
    {
        var cep = (await Api.Get("/v1/utils/cep/01310-100")).Expect(200);
        Assert.Equal("01310100", cep["zipCode"]!.GetValue<string>());
        Assert.Equal("Avenida Paulista", cep["street"]!.GetValue<string>());
        Assert.Equal("Bela Vista", cep["district"]!.GetValue<string>());
        Assert.Equal("São Paulo", cep["city"]!.GetValue<string>());
        Assert.Equal("3550308", cep["cityIbgeCode"]!.GetValue<string>());
        Assert.Equal("SP", cep["state"]!.GetValue<string>());
        // BrasilAPI fails: ViaCEP answers
        cep = (await Api.Get("/v1/utils/cep/99999999")).Expect(200);
        Assert.Equal("99999999", cep["zipCode"]!.GetValue<string>());
        Assert.Equal("Curitiba", cep["city"]!.GetValue<string>());
        (await Api.Get("/v1/utils/cep/00000000")).Problem(404, "not_found");
        Assert.Equal("CEP deve ter 8 dígitos.", (await Api.Get("/v1/utils/cep/123")).Expect(422)["errors"]!["cep"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task TheCnpjIsLookedUpAndCached()
    {
        var before = LookupStubs.CnpjCalls;
        for (var i = 0; i < 2; i++)
        {
            var cnpj = (await Api.Get("/v1/utils/cnpj/19131243000197")).Expect(200);
            Assert.Equal("EMPRESA TESTE LTDA", cnpj["legalName"]!.GetValue<string>());
            Assert.Equal("TESTE", cnpj["tradeName"]!.GetValue<string>());
            Assert.Equal("ATIVA", cnpj["status"]!.GetValue<string>());
            Assert.Equal("2013-10-03", cnpj["openedAt"]!.GetValue<string>());
            Assert.Equal("9430800", cnpj["cnae"]!["code"]!.GetValue<string>());
            Assert.Equal("1123456789", cnpj["phone"]!.GetValue<string>());
            Assert.Equal("AVENIDA PAULISTA", cnpj["address"]!["street"]!.GetValue<string>());
            Assert.Equal("3550308", cnpj["address"]!["cityIbgeCode"]!.GetValue<string>());
        }
        Assert.Equal(before + 1, LookupStubs.CnpjCalls);
        (await Api.Get("/v1/utils/cnpj/11222333000181")).Expect(404);
        (await Api.Get("/v1/utils/cnpj/11111111111111")).Expect(422);
    }

    [Fact]
    public async Task CitiesAndBanksNeedASession()
    {
        (await Api.Get("/v1/utils/banks")).Expect(401);
        (await Api.Get("/v1/utils/ibge/cities?state=AC")).Expect(401);
        var owner = await Api.Signup("Loja A");
        var cities = (await Api.Get("/v1/utils/ibge/cities?state=ac", owner)).Expect(200);
        Assert.Equal(["Acrelândia", "Rio Branco"], Strings(cities, "name"));
        Assert.Equal("1200401", cities[1]!["ibgeCode"]!.GetValue<string>());
        (await Api.Get("/v1/utils/ibge/cities?state=XX", owner)).Expect(422);
        Assert.Equal(["001", "104"], Strings((await Api.Get("/v1/utils/banks", owner)).Expect(200), "code"));
    }

    [Fact]
    public async Task EnumsHaveLabels()
    {
        (await Api.Get("/v1/enums")).Expect(401);
        var owner = await Api.Signup("Loja A");
        var enums = (await Api.Get("/v1/enums", owner)).Expect(200);
        Assert.NotNull(enums["paymentMethodKind"]);
        Assert.Equal("Pessoa física", enums["personType"]!.AsArray().First(o => o!["value"]!.GetValue<string>() == "individual")!["label"]!
            .GetValue<string>());
        Assert.Equal(27, enums["state"]!.AsArray().Count);
    }
}
