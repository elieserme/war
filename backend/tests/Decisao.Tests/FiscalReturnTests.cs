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
    private static readonly Decisao.Nfce.Street ReturnStreet =
        new("Rua Teste","1","Centro","Sao Paulo","3550308","01001000");

    /// <summary>Prepares an issuer and series for return document tests.</summary>
    private static async Task<(string Fiscal,Guid Series)> PrepareReturns(HttpClient c,string root,
        string state = "SP",string municipality = "3550308")
    {
        c.BaseAddress = new Uri(c.BaseAddress!, "/v1/auth/");
        var cnpj = Cnpj.WithDigits(root);
        Use(c,await Call(c,"signup",Signup(cnpj),201));
        var fiscal = await FiscalPath(c);
        (await c.PutAsJsonAsync(fiscal,new { cnpj,state,municipality,regime = "mei",
            stateRegistration = "110042490114",revision = 0 })).EnsureSuccessStatusCode();
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(SyntheticPfx(cnpj,password)),"file","test.pfx");
        form.Add(new StringContent(password),"password");
        (await c.PutAsync(fiscal+"/certificate",form)).EnsureSuccessStatusCode();
        return (fiscal,Id(await Call(c,fiscal+"/series",new { model = 55,series = 1,environment = "homologation" },201)));
    }

    /// <summary>Checks allocation of the original discount across successive returns.</summary>
    [Theory]
    [InlineData("55","791022110001")]
    [InlineData("65","791022120001")]
    [InlineData("55","791022150001",true)]
    public async Task FiscalReturnUsesOriginalItemsAndCumulativeDiscount(string model,string root,bool full = false)
    {
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal",TestKeys)));
        using var c = configured.CreateClient();
        var (fiscal,seriesId) = await PrepareReturns(c,root);
        var sourceSeries = model == "55" ? seriesId :
            Id(await Call(c,fiscal+"/series",new { model = 65,series = 1,environment = "homologation" },201));
        var (storeId,cash,paymentMethodId,_) = await Register(c);
        var productId = await DocumentProduct(c);
        var sale = await Call(c,"../sales-orders",new { storeId,complete = true,customerDocument = "12345678909",
            items = new[] { new { productId,quantity = 3 } },generalDiscountAmount = 0.01m,
            payments = new[] { new { paymentMethodId,amount = 29.99m } } },201);
        await Call(c,fiscal+"/tax/rules",new { scenario = new Scenario("mei","SP","SP","sale","consumer","19059090",0,null,null),
            validFrom = "2020-01-01",reference = "Synthetic",cfop = "5102",
            components = new[] { new Component("icms","102",0,0,false),new Component("pis","07",0,0,false),
                new Component("cofins","07",0,0,false) } },201);
        var docs = fiscal+"/simulation/documents";
        var returns = fiscal+"/simulation/returns";
        var original = Ids.New();
        await Call(c,docs,new { id = original,saleId = Id(sale),model,seriesId = sourceSeries,destination = "SP",recipient = "consumer",
            nfe = new { issuerAddress = ReturnStreet,customerAddress = ReturnStreet } },201);
        var path = docs+"/"+original;
        await Call(c,path+"/events",new { id = Ids.New(),action = "sign" });
        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        var key = XElement.Parse(await c.GetStringAsync(path+"/xml")).Element(ns+"infNFe")!.Attribute("Id")!.Value[3..];
        var refund = "../sales-orders/"+Id(sale)+"/returns";
        var ids = Enumerable.Range(0,full ? 2 : 4).Select(_ => Ids.New()).ToArray();
        foreach (var id in ids)
            await Call(c,refund,new { id,reason = "Troca",items = new[] { new { saleItemId = Id(FirstLine(sale)),quantity = full ? 3 : 1 } } },
                id == ids[^1] ? 409 : 201);
        var before = await Current(c,cash);
        foreach (var i in full ? new[] { 0 } : new[] { 1,2,0 })
        {
            var input = new { id = Ids.New(),saleReturnId = ids[i],seriesId,freightMode = 9 };
            if (full)
            {
                var replies = await Task.WhenAll(c.PostAsJsonAsync(returns,input),c.PostAsJsonAsync(returns,input));
                Assert.Equal(new[] { 200,201 },replies.Select(r => (int)r.StatusCode).Order());
                foreach (var response in replies) response.Dispose();
            }
            var result = await Call(c,returns,input,full ? 200 : 201);
            Assert.Equal(Value(result,"digest"),Value(await Call(c,returns,input),"digest"));
            await Call(c,returns,input with { id = Ids.New() },409);
            await Call(c,returns,input with { freightMode = 1 },409);
            var url = returns+"/"+input.id;
            Assert.Equal(original,(await Call(c,url)).GetProperty("originalId").GetGuid());
            var xml = XElement.Parse(await c.GetStringAsync(url+"/xml"));
            // Reads a return XML value for comparison with the original sale.
            string Field(string name) => xml.Descendants(ns+name).Single().Value;
            Assert.Equal(key,Field("chaveAcesso"));
            Assert.Equal("1",Field("nItem"));
            Assert.Equal("4",Field("finNFe"));
            Assert.Equal("0",Field("tpNF"));
            Assert.Equal("55",Field("mod"));
            Assert.Equal("1202",Field("CFOP"));
            Assert.Equal("90",Field("tPag"));
            Assert.Equal(full ? "29.99" : i == 1 ? "9.99" : "10.00",Field("vNF"));
            Assert.Equal("PAO FRANCES",Field("xProd"));
        }
        await Call(c,path+"/events",new { id = Ids.New(),action = "abandon",reason = "Teste" },409);
        Assert.Equal(before,await Current(c,cash));
    }

    /// <summary>Checks the imported supplier data and numbering rollback after a failed return.</summary>
    [Fact]
    public async Task FiscalReturnUsesImportedPurchaseAndRollsBackFailedNumber()
    {
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal",TestKeys)));
        using var c = configured.CreateClient();
        const string root = "791022130001";
        var (fiscal,seriesId) = await PrepareReturns(c,root);
        var (warehouseId,productId) = await StockItem(c);
        var issuer = Cnpj.WithDigits("791022140001");
        var supplierId = await Supplier(c,issuer);
        var prefix = $"352612{issuer}55001000000001112345678";
        var digit = 11 - prefix.Reverse().Select((ch,i) => (ch-'0')*(2+i%8)).Sum()%11;
        var key = prefix + (digit >= 10 ? 0 : digit);
        var xml = $"""
            <NFe xmlns="http://www.portalfiscal.inf.br/nfe"><infNFe Id="NFe{key}">
              <ide><mod>55</mod><nNF>1</nNF><serie>1</serie><dhEmi>2026-12-01T12:00:00-03:00</dhEmi>
                <tpAmb>2</tpAmb><tpNF>1</tpNF><finNFe>1</finNFe></ide>
              <emit><CNPJ>{issuer}</CNPJ><xNome>Origem</xNome><enderEmit><xLgr>Rua Teste</xLgr><nro>1</nro>
                <xBairro>Centro</xBairro><cMun>3550308</cMun><xMun>Sao Paulo</xMun><UF>SP</UF><CEP>01001000</CEP>
              </enderEmit><IE>110042490114</IE></emit><dest><CNPJ>{Cnpj.WithDigits(root)}</CNPJ></dest>
              <det nItem="7"><prod><cProd>A100</cProd><xProd>Teste</xProd><uCom>UN</uCom><NCM>19059090</NCM>
                <CFOP>5102</CFOP><qCom>2</qCom><vProd>20.00</vProd><vDesc>1</vDesc></prod>
                <imposto><ICMS><ICMSSN102><orig>0</orig><CSOSN>102</CSOSN></ICMSSN102></ICMS>
                <PIS><PISNT><CST>07</CST></PISNT></PIS><COFINS><COFINSNT><CST>07</CST></COFINSNT></COFINS></imposto></det>
              <total><ICMSTot><vProd>20</vProd><vDesc>1</vDesc><vNF>19</vNF></ICMSTot></total>
            </infNFe></NFe>
            """;
        var receipt = await Create(c,"purchase-receipts/import-nfe",new { xml,supplierId,warehouseId,generatePayable = false,
            items = new[] { new { number = 7,productId } } });
        var path = "../purchase-receipts/"+receipt;
        await Call(c,path+"/confirm",new {});
        await Call(c,path+"/return",new { reason = "Avaria" });
        var purchaseReturnId = Id((await Call(c,"../purchase-returns"))[0]);
        var url = fiscal+"/simulation/returns";
        var input = new { id = Ids.New(),seriesId,purchaseReturnId,issuerAddress = ReturnStreet };
        await Call(c,url,input with { purchaseReturnId = receipt },404);
        await Call(c,url,input with { issuerAddress = ReturnStreet with { Name = new string('A',100) } },422);
        await Call(c,url,input,201);
        await Call(c,url,input);
        await Call(c,url,input with { id = Ids.New() },409);
        var result = XElement.Parse(await c.GetStringAsync(url+"/"+input.id+"/xml"));
        // Reads the fiscal field used to verify the supplier return.
        string Field(string name) => result.Descendants(result.Name.Namespace+name).Single().Value;
        Assert.Equal(key,Field("chaveAcesso"));
        Assert.Equal("7",Field("nItem"));
        Assert.Equal("5202",Field("CFOP"));
        Assert.Equal("1",Field("tpNF"));
        Assert.Equal("1",Field("nNF"));
        Assert.Equal("19.00",Field("vNF"));
        Assert.Equal("0.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
    }
}
