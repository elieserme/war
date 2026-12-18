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

using Decisao.Infrastructure;
using Npgsql;
namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    private sealed class DispatchClock : TimeProvider
    {
        public DateTimeOffset Time = DateTimeOffset.UtcNow.AddSeconds(2);
        public override DateTimeOffset GetUtcNow() => Time;
    }

    private sealed class TestAuthorizer(string scenario,string host) : ISefazTransport
    {
        public int Sends;
        public int Checks;
        public int Lookups;
        public async Task<string> Exchange(FiscalPacket packet,FiscalAction action,CancellationToken ct)
        {
            using var request = SefazXml.Request(action,packet.Key,packet.Xml);
            var content = await request.Content!.ReadAsStringAsync(ct);
            Assert.Equal(host,request.RequestUri!.Host);
            const string ns = "http://www.portalfiscal.inf.br/nfe";
            var key = packet.Key;
            var digest = XElement.Parse(packet.Xml).Descendants(XName.Get("DigestValue","http://www.w3.org/2000/09/xmldsig#")).Single().Value;
            var protocol = $"""
                <protNFe versao="4.00"><infProt><tpAmb>2</tpAmb><chNFe>{key}</chNFe><dhRecbto>{DateTimeOffset.UtcNow.AddSeconds(-5):yyyy-MM-ddTHH:mm:sszzz}</dhRecbto><nProt>135260000000001</nProt>
                <digVal>{digest}</digVal><cStat>100</cStat></infProt></protNFe>
                """;
            string Reply(string service,string name,string code,string data) => $"""
                <soap:Envelope xmlns:soap="http://www.w3.org/2003/05/soap-envelope"><soap:Body>
                <nfeResultMsg xmlns="{ns}/wsdl/{service}"><{name} xmlns="{ns}" versao="4.00">
                <tpAmb>2</tpAmb><cStat>{code}</cStat><cUF>{key[..2]}</cUF>{data}</{name}></nfeResultMsg></soap:Body></soap:Envelope>
                """;
            if (action == FiscalAction.Status)
            {
                Checks++;
                Assert.Contains($"<cUF>{key[..2]}</cUF><xServ>STATUS</xServ>",content);
                return Reply("NFeStatusServico4","retConsStatServ",Checks == 1 ? "108" : "107","");
            }
            if (action == FiscalAction.Submit)
            {
                Sends++;
                Assert.Contains(packet.Xml,content);
                Assert.Contains("<indSinc>1</indSinc>",content);
                if (scenario is "225" or "656") return Reply("NFeAutorizacao4","retEnviNFe",scenario,"");
                if (scenario == "crash") throw new SimulatedCrash();
                if (scenario == "lost") throw new HttpRequestException();
                if (scenario == "mismatch") protocol = protocol.Replace(digest,"AAAAAAAAAAAAAAAAAAAAAAAAAAA=");
                return Reply("NFeAutorizacao4","retEnviNFe","104",protocol);
            }
            Lookups++;
            Assert.DoesNotContain(packet.Xml,content);
            Assert.Contains(key,content);
            return Reply("NFeConsultaProtocolo4","retConsSitNFe",scenario == "mismatch" ? "217" : "100",
                $"<chNFe>{key}</chNFe>"+(scenario == "mismatch" ? "" : protocol));
        }
    }

    private sealed class SimulatedCrash : Exception;

    [Theory]
    [InlineData("crash","791033140001")]
    [InlineData("lost","791033110001")]
    [InlineData("direct","791033120001")]
    [InlineData("mismatch","791033130001")]
    [InlineData("lost","791033150001","MA","2111300","SVAN","hom.sefazvirtual.fazenda.gov.br")]
    [InlineData("crash","791033160001","RJ","3304557","SVRS","nfe-homologacao.svrs.rs.gov.br")]
    [InlineData("direct","791033170001","SC","4205407","SVRS","nfe-homologacao.svrs.rs.gov.br")]
    [InlineData("direct","791033180001","MG","3106200","MG","hnfe.fazenda.mg.gov.br")]
    public async Task FiscalDispatchRecovery(string scenario,string root,string state = "SP",string municipality = "3550308",
        string authorizer = "SP",string host = "homologacao.nfe.fazenda.sp.gov.br")
    {
        const string model = "55";
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal",TestKeys)));
        using var c = configured.CreateClient();
        var (fiscal,seriesId) = await PrepareReturns(c,root,state,municipality);
        var address = ReturnStreet with { Municipality = municipality,City = "Cidade Teste" };
        var (storeId,_,paymentMethodId,_) = await Register(c);
        var productId = await DocumentProduct(c);
        var sale = await Call(c,"../sales-orders",new { storeId,complete = true,customerDocument = "12345678909",
            items = new[] { new { productId,quantity = 3 } },generalDiscountAmount = 0.01m,
            payments = new[] { new { paymentMethodId,amount = 29.99m } } },201);
        await Call(c,fiscal+"/tax/rules",new { scenario = new Scenario("mei",state,state,"sale","consumer","19059090",0,null,null),
            validFrom = "2020-01-01",reference = "Synthetic",cfop = "5102",
            components = new[] { new Component("icms","102",0,0,false),new Component("pis","07",0,0,false),
                new Component("cofins","07",0,0,false) } },201);
        var docs = fiscal+"/simulation/documents";
        var original = Ids.New();
        await Call(c,docs,new { id = original,saleId = Id(sale),model,seriesId,destination = state,recipient = "consumer",
            nfe = new { issuerAddress = address,customerAddress = address } },201);
        var path = docs+"/"+original;
        var route = fiscal+"/homologation/dispatches/"+original;
        await Call(c,route,new {},409);
        await Call(c,path+"/events",new { id = Ids.New(),action = "sign" });
        var posted = await Task.WhenAll(c.PostAsJsonAsync(route,new {}),c.PostAsJsonAsync(route,new {}));
        Assert.Equal(new[] { 200,202 },posted.Select(x => (int)x.StatusCode).Order());
        foreach (var r in posted) r.Dispose();
        await Call(c,path+"/events",new { id = Ids.New(),action = "abandon",reason = "Teste" },409);
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = new NpgsqlConnectionStringBuilder(db.Connection).Database, Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT tenant_id,company_id FROM fiscal.dispatch WHERE document_id=@id",owner);
        cmd.Parameters.AddWithValue("id",original);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var scope = new DispatchScope(reader.GetGuid(0),reader.GetGuid(1),storeId,Ids.New(),state);
        var clock = new DispatchClock();
        var gateway = new TestAuthorizer(scenario,host);
        var pending = await Call(c,route);
        Assert.Equal(authorizer,Value(pending,"authorizer"));
        Assert.Equal(state,Value(pending,"issuerState"));
        Task<bool> Run(DispatchScope s) => new FiscalQueue(db.Session,gateway,clock).RunOne(s,default);
        Assert.False(await Run(scope with { CompanyId = Ids.New() }));
        Assert.False(await Run(scope with { StoreId = Ids.New() }));
        Assert.False(await Run(scope with { State = state == "RJ" ? "SC" : "RJ" }));
        Assert.True(await Run(scope));
        Assert.Equal(0,gateway.Sends);
        Assert.Equal("108",Value(await Call(c,route),"serviceCode"));
        Assert.False(await Run(scope));
        clock.Time = clock.Time.AddMinutes(4);
        if (scenario == "crash")
        {
            await Assert.ThrowsAsync<SimulatedCrash>(() => Run(scope));
            Assert.False(await Run(scope));
        }
        else Assert.Single(await Task.WhenAll(Run(scope),Run(scope)),x => x);
        if (scenario != "direct")
        {
            Assert.Equal("lookup",Value(await Call(c,route),"status"));
            await Call(c,route+"/protocol",status:404);
            for (int i = 0;i < (scenario == "mismatch" ? 6 : 1);i++)
            {
                clock.Time = clock.Time.AddHours(1);
                Assert.True(await Run(scope));
            }
        }
        var final = await Call(c,route,new {});
        Assert.Equal(scenario == "mismatch" ? "review" : "authorized",Value(final,"status"));
        if (scenario != "mismatch") Assert.Contains("135260000000001",await c.GetStringAsync(route+"/protocol"));
        else await Call(c,route+"/protocol",status:404);
        clock.Time = clock.Time.AddDays(1);
        Assert.False(await Run(scope));
        Assert.Equal(1,gateway.Sends);
        Assert.Equal(2,gateway.Checks);
        Assert.Equal(scenario == "direct" ? 0 : scenario == "mismatch" ? 6 : 1,gateway.Lookups);
    }
}
