using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Xml.Linq;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Tax;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Reconciles interstate invoice amounts against allocated costs and tax groups.</summary>
    [Theory]
    [InlineData("781002340001","taxpayer","1","500")]
    [InlineData("781002350001","exempt","2","103")]
    [InlineData("781002360001","consumer","9","400")]
    [InlineData("781002370001","taxpayer","1","300")]
    public async Task InterstateNfeBalancesCostsAndTaxes(string root,string recipient,string indicator,string code)
    {
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal",TestKeys)));
        using var c = configured.CreateClient();
        c.BaseAddress = new Uri("http://localhost/v1/auth/");
        var cnpj = Cnpj.WithDigits(root);
        var customerDocument = Cnpj.WithDigits("612123450001");
        const string regime = "simples_nacional";
        Use(c,await Call(c,"signup",new { company = new { cnpj,legalName = "Demo",tradeName = "Demo",taxRegime = regime },
            user = new { name = "Teste",email = Email(cnpj),password = Password,acceptTerms = true } },201));
        var fiscal = await FiscalPath(c);
        (await c.PutAsJsonAsync(fiscal,new { cnpj,state = "SP",municipality = "3550308",regime,
            stateRegistration = "110042490114",revision = 0 })).EnsureSuccessStatusCode();
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(SyntheticPfx(cnpj,password)),"file","test.pfx");
        form.Add(new StringContent(password),"password");
        (await c.PutAsync(fiscal+"/certificate",form)).EnsureSuccessStatusCode();
        var (storeId,cash,paymentMethodId,_) = await Register(c);
        var productId = await DocumentProduct(c);
        var second = await Create(c,"products",new { name = "Teste",sku = "SEC",unitId = await UnitId(c),
            salePrice = 10,ncm = "19059091",cest = "1234567",controlsStock = false });
        var sale = await Call(c,"../sales-orders",new { storeId,customerDocument,complete = true,
            freightAmount = 1.01m, otherAmount = .03m,
            items = new[] { new { productId,quantity = 1 },new { productId = second,quantity = 1 } },
            payments = new[] { new { paymentMethodId,amount = 21.04m } } },201);
        var series = await Call(c,fiscal+"/series",new { model = 55,series = 1,environment = "homologation" },201);
        // Builds the interstate tax policy for the test sale.
        async Task Rule(bool first,bool? other)
        {
            var scenario = new Scenario(regime,"SP","MG","sale",recipient,first ? "19059090" : "19059091",0,first ? null : "1234567",null);
            // Creates a component with the selected situation code and rate.
            Component Group(string name,string cst,decimal rate = 0,string? classification = null) =>
                new(name,cst,rate,0,true,classification,other);
            await Call(c,fiscal+"/tax/rules",new { scenario,validFrom = other == null ? "2020-01-01" : "2021-01-01",
                reference = "Synthetic",cfop = "6102",components = new[] { Group("icms",first ? "102" : code),
                    Group("pis","07"),Group("cofins","07"),Group("ibs_state","000",1,"000001"),
                    Group("ibs_city","000",.5m,"000001"),Group("cbs","000",2,"000001") } },201);
        }
        await Rule(true,true);
        await Rule(false,null);
        var address = new { name = "Rua Teste",number = "1",district = "Centro",city = "Sao Paulo",
            municipality = "3550308",zip = "01001000" };
        var customer = address with { city = "Belo Horizonte",municipality = "3106200",zip = "30110001" };
        var retained = new { saleItemId = Id(sale.GetProperty("items")[1]),basis = 12,rate = 18,substituteAmount = 1,retainedAmount = 1.16m };
        var layout = new { issuerAddress = address,customerAddress = customer,freightMode = 0,finalConsumer = recipient == "consumer",
            stateRegistration = indicator == "1" ? "123456789" : null,retained = code == "500" ? new[] { retained } : null };
        var input = new { id = Ids.New(),saleId = Id(sale),model = "55",seriesId = Id(series),destination = "MG",recipient,nfe = layout };
        var docs = fiscal+"/simulation/documents";
        await Call(c,docs,input with { nfe = layout with { customerAddress = address } },422);
        await Call(c,docs,input with { nfe = layout with { freightMode = 9 } },422);
        await Call(c,docs,input with { nfe = layout with { stateRegistration = indicator == "1" ? null : "12345" } },422);
        var failed = await Call(c,docs,input,422);
        Assert.Equal("includeOther",Value(failed,"field"));
        Assert.Equal(0,(await Call(c,fiscal)).GetProperty("series")[0].GetProperty("lastNumber").GetInt32());
        await Rule(false,true);
        var mismatch = await Call(c,docs,input with { nfe = layout with {
            retained = code == "500" ? null : new[] { retained } } },422);
        Assert.Equal("retained_tax_mismatch",Value(mismatch,"code"));
        Assert.Equal(retained.saleItemId,mismatch.GetProperty("saleItemId").GetGuid());
        await Call(c,docs,input,201);
        var path = docs+"/"+input.id;
        using var reply = await c.PostAsJsonAsync(path+"/events",new { id = Ids.New(),action = "sign" });
        Assert.True(reply.IsSuccessStatusCode,await reply.Content.ReadAsStringAsync());
        var xml = XElement.Parse(await c.GetStringAsync(path+"/xml"));
        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        // Requires a single occurrence of the requested XML tag.
        string One(string tag) => xml.Descendants(ns+tag).Single().Value;
        // Reads repeated fields for comparison across invoice items.
        string[] All(string tag) => xml.Descendants(ns+tag).Select(x => x.Value).ToArray();
        Assert.Equal("2",One("idDest"));
        Assert.Equal(indicator,One("indIEDest"));
        Assert.Equal(customerDocument,xml.Element(ns+"infNFe")!.Element(ns+"dest")!.Element(ns+"CNPJ")!.Value);
        Assert.Equal(new[] { "SP","MG" },All("UF"));
        Assert.Equal(recipient == "consumer" ? "1" : "0",One("indFinal"));
        Assert.Equal(indicator == "1" ? 2 : 1,All("IE").Length);
        Assert.Equal(new[] { "0.51","0.50","1.01" },All("vFrete"));
        Assert.Equal(new[] { "0.02","0.01","0.03" },All("vOutro"));
        Assert.Equal(new[] { "102",code },All("CSOSN"));
        if (code == "500") Assert.Equal("1.16",One("vICMSSTRet"));
        Assert.Equal(new[] { "10.53","10.51" },All("vItem"));
        Assert.Equal("21.04",One("vNF"));
        Assert.Equal("21.04",One("vNFTot"));
        Assert.Equal("21.04",One("vBCIBSCBS"));
        Assert.Equal("0.42",All("vCBS").Last());
        Assert.Equal("0.32",All("vIBS").Last());
        Assert.Equal("71.04",await Current(c,cash));
    }
}
