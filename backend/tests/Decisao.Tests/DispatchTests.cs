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
        /// <summary>Returns the controlled clock used to advance retries without waiting.</summary>
        public override DateTimeOffset GetUtcNow() => Time;
    }

    private sealed class InvoiceGateway : ISefazTransport
    {
        public int Sent;
        /// <summary>Simulates an authorizer response for a queued fiscal action.</summary>
        public Task<string> Exchange(FiscalPacket packet,FiscalAction action,CancellationToken ct)
        {
            using var request = SefazXml.Request(action,packet.Key,packet.Xml);
            var lookup = action == FiscalAction.Lookup;
            if (!lookup)
            {
                Assert.Equal(FiscalAction.InvoiceEvent,action);
                Assert.Equal("/ws/nferecepcaoevento4.asmx",request.RequestUri!.AbsolutePath);
                if (++Sent == 1) throw new IOException("Lost reply");
            }
            const string ns = "http://www.portalfiscal.inf.br/nfe";
            var type = lookup ? "110110" : "110111";
            var item = $"""
                <retEvento versao="1.00"><infEvento><tpAmb>2</tpAmb><cOrgao>35</cOrgao><chNFe>{packet.Key}</chNFe>
                <tpEvento>{type}</tpEvento><nSeqEvento>1</nSeqEvento><cStat>135</cStat><nProt>135260000000002</nProt></infEvento></retEvento>
                """;
            var service = lookup ? "NFeConsultaProtocolo4" : "NFeRecepcaoEvento4";
            var inner = lookup
                ? $"""<retConsSitNFe versao="4.00" xmlns="{ns}"><cUF>35</cUF><tpAmb>2</tpAmb><cStat>100</cStat><chNFe>{packet.Key}</chNFe><procEventoNFe>{item}</procEventoNFe></retConsSitNFe>"""
                : $"""<retEnvEvento versao="1.00" xmlns="{ns}"><tpAmb>2</tpAmb><cOrgao>35</cOrgao><cStat>128</cStat>{item}</retEnvEvento>""";
            return Task.FromResult($"""
                <Envelope xmlns="http://www.w3.org/2003/05/soap-envelope"><Body><nfeResultMsg xmlns="{ns}/wsdl/{service}">{inner}</nfeResultMsg></Body></Envelope>
                """);
        }
    }

    /// <summary>Emulates the selected authorizer scenario and records submission and lookup counts.</summary>
    private sealed class TestAuthorizer(string scenario,string host) : ISefazTransport
    {
        public int Sends;
        public int Checks;
        public int Lookups;
        /// <summary>Exercises the test transport path for this fiscal operation.</summary>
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
            // Builds the provider reply expected by the dispatch parser.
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

    /// <summary>Exercises recovery after ambiguous fiscal submission results.</summary>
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
        var overview=await Call(c,fiscal+"/monitor?model=55&filter=pending");
        var item=Assert.Single(overview.GetProperty("items").EnumerateArray());
        Assert.Equal(original,Id(item));
        Assert.True(item.GetProperty("dispatched").GetBoolean());
        Assert.False(item.GetProperty("overdue").GetBoolean());
        if (scenario=="direct" && state=="SP")
        {
            await reader.CloseAsync();
            await using var delay=new NpgsqlCommand("UPDATE fiscal.dispatch SET next_attempt=now()-interval '16 minutes' WHERE document_id=@id",owner);
            delay.Parameters.AddWithValue("id",original);
            Assert.Equal(1,await delay.ExecuteNonQueryAsync());
            var due=await Call(c,fiscal+"/monitor?filter=overdue");
            Assert.Equal(original,Id(Assert.Single(due.GetProperty("items").EnumerateArray())));
        }
        Assert.Equal(authorizer,Value(pending,"authorizer"));
        Assert.Equal(state,Value(pending,"issuerState"));
        // Runs one worker pass against the specified dispatch scope.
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
        var updated=await Call(c,fiscal+"/monitor?filter="+Value(final,"status"));
        Assert.Equal(original,Id(Assert.Single(updated.GetProperty("items").EnumerateArray())));
        Assert.Equal(0,updated.GetProperty("totals").GetProperty("overdue").GetInt32());
        Assert.Equal(scenario=="mismatch"?1:0,updated.GetProperty("totals").GetProperty("repeated").GetInt32());
        if (scenario != "mismatch") Assert.Contains("135260000000001",await c.GetStringAsync(route+"/protocol"));
        else await Call(c,route+"/protocol",status:404);
        clock.Time = clock.Time.AddDays(1);
        Assert.False(await Run(scope));
        Assert.Equal(1,gateway.Sends);
        Assert.Equal(2,gateway.Checks);
        if (scenario == "mismatch")
        {
            await Call(c,route+"/processed",status:404);
            Assert.True(final.GetProperty("canRecheck").GetBoolean());
            {
                var again = new { id = Ids.New(),reason = "Consultar apenas pela chave" };
                await Call(c,route+"/recheck",again,202);
                await Call(c,route+"/recheck",again);
                Assert.Equal("lookup",Value(await Call(c,route),"status"));
                Assert.True(await Run(scope));
                Assert.Equal(1,gateway.Sends);
                await Call(c,route+"/recheck",again with {id=Ids.New()},409);
            }
        }
        else
        {
            var processed = XElement.Parse(await c.GetStringAsync(route+"/processed"));
            XNamespace n = "http://www.portalfiscal.inf.br/nfe";
            Assert.Equal(n+"nfeProc",processed.Name);
            Assert.NotNull(processed.Element(n+"NFe"));
            Assert.Equal("135260000000001",processed.Element(n+"protNFe")!.Element(n+"infProt")!.Element(n+"nProt")!.Value);
        }
        if (scenario == "direct" && state == "SP")
        {
            var events = route+"/invoice-events";
            var correct = new { id = Ids.New(),action = "correct",reason = "Corrigir a referencia interna do pedido de teste" };
            var cancel = new { id = Ids.New(),action = "cancel",reason = "Venda de teste desfeita antes da saida",goodsNotDispatched = true };
            await Call(c,events,cancel with {goodsNotDispatched = false},422);
            await Call(c,events,correct,202);
            await Call(c,events,correct);
            await Call(c,events,cancel,409);
            var fake = new InvoiceGateway();
            var queue = new FiscalQueue(db.Session,fake,clock);
            Assert.True(await queue.RunOne(scope,default));
            Assert.False(await queue.RunOne(scope,default));
            clock.Time = clock.Time.AddMinutes(3);
            Assert.True(await queue.RunOne(scope,default));
            Assert.Equal(1,fake.Sent);
            Assert.Equal("accepted",Value((await Call(c,route)).GetProperty("events")[0],"status"));
            clock.Time = DateTimeOffset.UtcNow;
            await Call(c,events,cancel,202);
            await Call(c,"../sales-orders/"+Id(sale)+"/cancel",new { cancel.reason },409);
            Assert.True(await queue.RunOne(scope,default));
            Assert.Equal("cancelled",Value(await Call(c,route),"status"));
            var cancelled=await Call(c,fiscal+"/monitor?model=55&filter=cancellation");
            Assert.Equal("cancelled",Value(Assert.Single(cancelled.GetProperty("items").EnumerateArray()),"state"));
            await Call(c,events,cancel);
            await Call(c,events,correct with {id = Ids.New()},409);
            Assert.Equal(2,fake.Sent);
        }
        Assert.Equal(scenario == "direct" ? 0 : scenario == "mismatch" ? 7 : 1,gateway.Lookups);
    }
}
