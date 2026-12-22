using Decisao.Infrastructure;
using System.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Api.Common.Validation;
using Decisao.Nfce;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Validates state-specific invoice output against the local schemas.</summary>
    [Fact]
    public async Task NfeLocalSchemasForAllStates()
    {
        string[] capitals = [
            "RO1100205","AC1200401","AM1302603","RR1400100","PA1501402","AP1600303","TO1721000",
            "MA2111300","PI2211001","CE2304400","RN2408102","PB2507507","PE2611606","AL2704302",
            "SE2800308","BA2927408","MG3106200","ES3205309","RJ3304557","SP3550308","PR4106902",
            "SC4205407","RS4314902","MS5002704","MT5103403","GO5208707","DF5300108"
        ];
        Assert.Equal(Cnpj.States.Order(),capitals.Select(x => x[..2]).Order());
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var cnpj = Cnpj.WithDigits("791011170001");
        using var cert = X509CertificateLoader.LoadPkcs12(SyntheticPfx(cnpj,password),password,X509KeyStorageFlags.EphemeralKeySet);
        using var key = cert.GetRSAPrivateKey();
        var writer = new NfeWriter();
        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        var portals = new HashSet<string>();
        foreach (var capital in capitals)
        foreach (var model in new[] { "55","65" })
        {
            var state = capital[..2];
            var municipality = capital[2..];
            var address = new Street("Rua Teste","1","Centro","Cidade Teste",municipality,"01001000");
            var product = new { factor = 1,sku = "100",name = "Teste",unit = "UN",barcode = (string?)null };
            var tax = new { input = new { amounts = new { unitPrice = 10,quantity = 1,discount = 0,freight = 0 } },
                item = new { origin = 0,ncm = "19059090",cest = (string?)null },gross = 10,
                rule = new { policy = new { cfop = "5102" } },
                components = new[] { "icms","pis","cofins" }.Select(t => new { tax = t,code = t == "icms" ? "102" : "07",rate = 0,amount = 0,deduction = 0 }) };
            var snapshot = new { issuer = new { cnpj,state,municipality,regime = "mei",stateRegistration = "110042490114" },
                customerDocument = "12345678909",issueDate = "2026-12-17",series = 1,number = 2,total = 10,
                nfe = new { layout = new Layout(address,address),legalName = "Teste",numericCode = "67891922" },
                items = new[] { new { product,tax } } };
            var document = new LocalDocument { Id = Ids.New(),Model = model,Category = "goods",Request = "{}",
                CreatedAt = new DateTime(2026,12,17,15,0,0,DateTimeKind.Utc),
                Snapshot = JsonSerializer.Serialize(snapshot,JsonSerializerOptions.Web) };
            var signed = writer.Write(document,cert,key!);
            var xml = XElement.Parse(signed);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signed)));
            var access = SefazXml.Inspect(signed,digest,cnpj);
            if (model == "65")
            {
                if (state == "SP") Assert.NotNull(access);
                else Assert.Null(access);
            }
            else
            {
                Assert.NotNull(access);
                var endpoint = state switch
                {
                    "AM" => "homnfe.sefaz.am.gov.br",
                    "BA" => "hnfe.sefaz.ba.gov.br",
                    "GO" => "homolog.sefaz.go.gov.br",
                    "MG" => "hnfe.fazenda.mg.gov.br",
                    "MS" => "hom.nfe.sefaz.ms.gov.br",
                    "MT" => "homologacao.sefaz.mt.gov.br",
                    "PE" => "nfehomolog.sefaz.pe.gov.br",
                    "PR" => "homologacao.nfe.sefa.pr.gov.br",
                    "RS" => "nfe-homologacao.sefazrs.rs.gov.br",
                    "SP" => "homologacao.nfe.fazenda.sp.gov.br",
                    "MA" => "hom.sefazvirtual.fazenda.gov.br",
                    _ => "nfe-homologacao.svrs.rs.gov.br"
                };
                foreach (var action in Enum.GetValues<FiscalAction>())
                {
                    if (action == FiscalAction.Cancel || action == FiscalAction.InvoiceEvent && state != "SP")
                    {
                        Assert.Throws<InvalidDataException>(() => SefazXml.Request(action,access,signed));
                        continue;
                    }
                    using var request = SefazXml.Request(action,access,signed);
                    Assert.Equal("https",request.RequestUri!.Scheme);
                    Assert.Equal(endpoint,request.RequestUri.Host);
                    Assert.Empty(request.RequestUri.Query);
                    var body = await request.Content!.ReadAsStringAsync();
                    if (action == FiscalAction.InvoiceEvent) Assert.Equal("/ws/nferecepcaoevento4.asmx",request.RequestUri.AbsolutePath);
                    if (action == FiscalAction.Status) Assert.Contains($"<cUF>{municipality[..2]}</cUF>",body);
                    if (action == FiscalAction.Submit) Assert.Contains(signed,body);
                    if (action == FiscalAction.Lookup) Assert.Contains($"<chNFe>{access}</chNFe>",body);
                }
                var other = state == "RJ" ? "SC" : "RJ";
                var altered = signed.Replace($"<UF>{state}</UF>",$"<UF>{other}</UF>");
                Assert.Null(SefazXml.Inspect(altered,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(altered))),cnpj));
            }
            Assert.Equal(municipality[..2],xml.Descendants(ns+"cUF").Single().Value);
            Assert.All(xml.Descendants(ns+"UF"),x => Assert.Equal(state,x.Value));
            Assert.StartsWith("NFe"+municipality[..2],xml.Element(ns+"infNFe")!.Attribute("Id")!.Value);
            if (model == "65") Assert.True(portals.Add(xml.Descendants(ns+"qrCode").Single().Value.Split('?')[0]),state);
        }
        Assert.Equal(27,portals.Count);
        Assert.Equal(-5,Regions.Zone("AM","1301407").BaseUtcOffset.Hours);
        Assert.Equal(-4,Regions.Zone("AM","1302603").BaseUtcOffset.Hours);
        Assert.Equal(-2,Regions.Zone("PE","2605459").BaseUtcOffset.Hours);
    }
}
