using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Xml;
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
    [Theory]
    [InlineData("55","791011110001",false)]
    [InlineData("65","791011120001",false)]
    [InlineData("65","791011130001",true)]
    [InlineData("55","791011140001",false,"simples_nacional")]
    [InlineData("65","791011150001",false,"simples_nacional")]
    public async Task NfeSignedHomologationLayout(string model,string root,bool badAddress,string regime = "mei")
    {
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal",TestKeys)));
        using var c = configured.CreateClient();
        c.BaseAddress = new Uri("http://localhost/v1/auth/");
        var cnpj = Cnpj.WithDigits(root);
        Use(c,await Call(c,"signup",new { company = new { cnpj,legalName = "Demo",tradeName = "Demo",taxRegime = regime },
            user = new { name = "Teste",email = Email(cnpj),password = Password,acceptTerms = true } },201));
        var fiscal = await FiscalPath(c);
        (await c.PutAsJsonAsync(fiscal,new { cnpj,state = "SP",municipality = "3550308",regime,
            stateRegistration = "110042490114",revision = 0 })).EnsureSuccessStatusCode();
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfx = SyntheticPfx(cnpj,password);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(pfx),"file","test.pfx");
        form.Add(new StringContent(password),"password");
        (await c.PutAsync(fiscal+"/certificate",form)).EnsureSuccessStatusCode();
        var (storeId,_,paymentMethodId,_) = await Register(c);
        var productId = await DocumentProduct(c);
        var saleId = await Create(c,"sales-orders",new { storeId,complete = true,customerDocument = model == "55" ? "12345678909" : null,
            items = new[] { new { productId,quantity = 2 } },payments = new[] { new { paymentMethodId,amount = 20 } } });
        var series = await Call(c,fiscal+"/series",new { model = int.Parse(model),series = 1,environment = "homologation" },201);
        await Call(c,fiscal+"/tax/rules",new { scenario = new Scenario(regime,"SP","SP","sale","consumer","19059090",0,null,null),
            validFrom = "2020-01-01",reference = "Synthetic",cfop = "5102",
            components = new[] { new Component("icms","102",0,0,false),new Component("pis","07",0,0,false),
                new Component("cofins","07",0,0,false) } },201);
        var docs = fiscal+"/simulation/documents";
        var address = new { name = badAddress ? new string('A',100) : "Rua Teste",number = "1",district = "Centro",
            city = "Sao Paulo",municipality = "3550308",zip = "01001000" };
        var input = new { id = Ids.New(),saleId,model,seriesId = Id(series),destination = "SP",recipient = "consumer",
            nfe = new { issuerAddress = address,customerAddress = model == "55" ? address : null } };
        await Call(c,docs,input with { destination = "RJ" },422);
        await Call(c,docs,input,201);
        await Call(c,docs,input);
        var path = docs+"/"+input.id;
        var sign = new { id = Ids.New(),action = "sign" };
        using var reply = await c.PostAsJsonAsync(path+"/events",sign);
        var body = await reply.Content.ReadAsStringAsync();
        if (badAddress)
        {
            Assert.Equal(422,(int)reply.StatusCode);
            Assert.Contains("nfe_schema_invalid",body);
            Assert.DoesNotContain(address.name,body);
            Assert.Equal("requested",Value((await Call(c,path)).GetProperty("document"),"status"));
            await Call(c,path+"/xml",status:404);
            return;
        }
        Assert.True(reply.IsSuccessStatusCode,body[..Math.Min(1200,body.Length)]);
        Assert.Equal("validated",Value(await Call(c,path+"/events",sign),"status"));
        await Call(c,path+"/events",new { id = Ids.New(),action = "submit" },409);
        var xml = new XmlDocument { PreserveWhitespace = true,XmlResolver = null };
        xml.LoadXml(await c.GetStringAsync(path+"/xml"));
        const string ns = "http://www.portalfiscal.inf.br/nfe";
        XmlElement Field(string name) => (XmlElement)xml.GetElementsByTagName(name,ns)[0]!;
        Assert.Equal("NFe",xml.DocumentElement!.LocalName);
        Assert.Equal("4.00",Field("infNFe").GetAttribute("versao"));
        Assert.Equal(model,Field("mod").InnerText);
        Assert.Equal(regime == "mei" ? "4" : "1",Field("CRT").InnerText);
        Assert.Equal("2",Field("tpAmb").InnerText);
        Assert.Equal("20.00",Field("vNF").InnerText);
        var id = Field("infNFe").GetAttribute("Id");
        Assert.Matches("^NFe[0-9]{44}$",id);
        Assert.Equal(cnpj,id.Substring(9,14));
        var weights = Enumerable.Range(0,43).Select(i => 2+i%8);
        var remainder = id[3..^1].Reverse().Zip(weights,(digit,w) => (digit-'0')*w).Sum()%11;
        Assert.Equal(remainder < 2 ? 0 : 11-remainder,id[^1]-'0');
        Assert.Equal(id[^1].ToString(),Field("cDV").InnerText);
        if (model == "65") Assert.EndsWith("?p="+id[3..]+"|3|2",Field("qrCode").InnerText);
        else Assert.Equal("12345678909",Field("CPF").InnerText);
        using var cert = X509CertificateLoader.LoadPkcs12(pfx,password,X509KeyStorageFlags.EphemeralKeySet);
        bool Verify()
        {
            var signed = new SignedXml(xml);
            signed.LoadXml((XmlElement)xml.DocumentElement.LastChild!);
            Assert.Equal("#"+id,((Reference)signed.SignedInfo!.References[0]!).Uri);
            return signed.CheckSignature(cert,true);
        }
        Assert.True(Verify());
        Field("vNF").InnerText = "21.00";
        Assert.False(Verify());
    }
}
