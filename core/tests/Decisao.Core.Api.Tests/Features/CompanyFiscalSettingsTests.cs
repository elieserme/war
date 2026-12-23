using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class CompanyFiscalSettingsTests(ApiFixture fixture)
{
    [Fact]
    public async Task CompanySettingsKeepBothWireFormatsAndProtectCsc()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Configuração");
        const string url = "/v1/fiscal/settings";
        var initial = (await api.Get(url, owner)).Expect(200);
        Assert.Equal("homologacao", initial.S("nfe.environment"));
        Assert.Equal("false", initial.S("nfce.cscSet"));
        var production = new { nfce = new { environment = "producao" } };
        (await api.Put(url, production, owner)).Invalid("confirmProduction");

        var data = new
        {
            nfe = new { enabled = true, series = 5, operationNature = "Venda local" },
            nfce = new { enabled = false, cscId = 10, csc = "synthetic-token" },
            nfse = new { issRate = "2.50" }
        };
        var saved = (await api.Put(url, data, owner)).Expect(200);
        Assert.Equal("5", saved.S("nfe.series"));
        Assert.Equal("5", saved.S("nfeSeries"));
        Assert.Equal("true", saved.S("nfce.cscSet"));
        Assert.Equal("2.50", saved.S("nfse.issRate"));
        Assert.DoesNotContain("synthetic-token", saved.ToJsonString());
        (await api.Put(url, new { nfce = new { csc = "replacement" } }, owner)).Invalid("nfce.cscId");
        var keep = (await api.Put(url, new { nfce = new { series = 2, cscId = 11 } }, owner)).Expect(200);
        Assert.Equal("10", keep.S("nfce.cscId"));
        Assert.Equal("true", keep.S("nfce.cscSet"));
        Assert.Equal("5", keep.S("nfe.series"));
        var clear = (await api.Put(url, new { nfce = new { csc = "" } }, owner)).Expect(200);
        Assert.Equal("false", clear.S("nfce.cscSet"));
        Assert.Equal("null", clear.S("nfce.cscId"));
        foreach (var key in new[] { "nfe", "nfce", "nfse" }) clear.AsObject().Remove(key);
        clear["nfeSeries"] = 6;
        var flat = (await api.Put(url, clear, owner)).Expect(200);
        Assert.Equal("6", flat.S("nfe.series"));
        Assert.Equal("6", (await api.Get(url, owner)).Expect(200).S("nfeSeries"));
    }
}
