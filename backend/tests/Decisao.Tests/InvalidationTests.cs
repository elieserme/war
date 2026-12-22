using System.Net.Http.Json;
using System.Security.Cryptography.Xml;
using System.Xml;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Simulates the selected numbering invalidation outcome without contacting an authority.</summary>
    private sealed class InvalidationGateway(string scenario) : ISefazTransport,IInvalidationTransport
    {
        public int Sends;
        /// <summary>Simulates the fiscal transport used alongside numbering invalidation.</summary>
        public Task<string> Exchange(FiscalPacket packet,FiscalAction action,CancellationToken ct) =>
            throw new InvalidOperationException("No invoice submission expected");

        /// <summary>Returns the simulated authority result for an unused number range.</summary>
        public async Task<string> Invalidate(DispatchScope scope,NumberInvalidation row,SigningCredential credential,CancellationToken ct)
        {
            Sends++;
            using var request = SefazXml.InvalidationRequest(row.SignedXml);
            Assert.Equal("https://homologacao.nfce.fazenda.sp.gov.br/ws/NFeInutilizacao4.asmx",request.RequestUri!.AbsoluteUri);
            Assert.Contains(row.SignedXml,await request.Content!.ReadAsStringAsync(ct));
            if (scenario == "lost") throw new HttpRequestException();
            if (scenario == "crash") throw new SimulatedCrash();
            const string ns = "http://www.portalfiscal.inf.br/nfe";
            var code = scenario == "reject" ? "241" : "102";
            var response = $"""
                <Envelope xmlns="http://www.w3.org/2003/05/soap-envelope"><Body>
                <nfeResultMsg xmlns="{ns}/wsdl/NFeInutilizacao4"><retInutNFe xmlns="{ns}" versao="4.00">
                <infInut><tpAmb>2</tpAmb><verAplic>SP</verAplic><cStat>{code}</cStat><xMotivo>Teste</xMotivo>
                <cUF>35</cUF><ano>{row.Year%100:D2}</ano><CNPJ>{row.Cnpj}</CNPJ><mod>65</mod><serie>9</serie>
                <nNFIni>1</nNFIni><nNFFin>2</nNFFin><dhRecbto>2026-12-18T09:30:00-03:00</dhRecbto>
                <nProt>135260000000003</nProt></infInut></retInutNFe></nfeResultMsg></Body></Envelope>
                """;
            if (code == "102")
            {
                foreach (var altered in new[] { response.Replace("<tpAmb>2","<tpAmb>1"),response.Replace("<serie>9","<serie>8"),
                    response.Replace(row.Cnpj,"00000000000000"),response.Replace("135260000000003","") })
                    Assert.Throws<InvalidDataException>(() => SefazXml.InvalidationReply(altered,row));
            }
            return scenario == "wrong" ? response.Replace("<nNFFin>2","<nNFFin>3") : response;
        }
    }

    /// <summary>Exercises invalidation of eligible central numbers and protection of occupied slots.</summary>
    [Theory]
    [InlineData("ok","791045110001","invalidated")]
    [InlineData("wrong","791045120001","review")]
    [InlineData("lost","791045130001","review")]
    [InlineData("crash","791045140001","review")]
    [InlineData("reject","791045150001","rejected")]
    public async Task InvalidateCentralNumbers(string scenario,string root,string expected)
    {
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal",TestKeys)));
        using var c = configured.CreateClient();
        var (fiscal,other) = await PrepareReturns(c,root);
        var (storeId,_,paymentMethodId,_) = await Register(c);
        var seriesId = Id(await Call(c,fiscal+"/series",new { model = 65,series = 9,environment = "homologation" },201));
        var series = fiscal+"/series/"+seriesId;
        var reserve = series+"/reservations";
        var route = series+"/invalidations";
        var first = Ids.New();
        var second = Ids.New();
        foreach (var documentId in new[] {first,second}) await Call(c,reserve,new { documentId },201);
        var slots = (await Call(c,series+"/gaps")).GetProperty("items");
        Assert.Equal(2,slots.GetArrayLength());
        var year = slots[0].GetProperty("year").GetInt32();
        var input = new { id = Ids.New(),year,first = 1,last = 2,reason = "Reservas encerradas sem emissão fiscal",
            reservations = new[] { first,second } };
        await Call(c,fiscal+"/series/"+other+"/invalidations",input,404);
        await Call(c,route,input with { last = 3 },409);
        await Call(c,route,input with { year = year-1 },409);
        await Call(c,route,input with { reservations = new[] { second,first } },409);
        await Call(c,route,input with { reason = "curto" },422);
        await GoodsRule(c,fiscal);
        var productId = await DocumentProduct(c);
        var saleId = await Create(c,"sales-orders",new { storeId,complete = true,items = new[] { new { productId,quantity = 2 } },
            payments = new[] { new { paymentMethodId,amount = 20 } } });
        var docs = fiscal+"/simulation/documents";
        var doc = new { id = second,saleId,model = "65",seriesId,destination = "SP",recipient = "consumer" };
        await Call(c,docs,doc,201);
        await Call(c,route,input,409);
        await Call(c,docs+"/"+second+"/events",new { id = Ids.New(),action = "abandon",input.reason });
        var calls = await Task.WhenAll(c.PostAsJsonAsync(route,input),c.PostAsJsonAsync(route,input));
        foreach (var call in calls) Assert.True(call.IsSuccessStatusCode,await call.Content.ReadAsStringAsync());
        Assert.Equal(new[] { 200,202 },calls.Select(x => (int)x.StatusCode).Order());
        foreach (var call in calls) call.Dispose();
        await Call(c,route,input with { id = Ids.New(),first = 2,reservations = new[] { second } },409);
        await Call(c,route,input with { reason = "Outra justificativa para o pedido" },409);
        await Call(c,docs,doc with { id = first },409);
        await Call(c,reserve,new { documentId = first },409);
        var path = route+"/"+input.id;
        var pending = await Call(c,path);
        var xml = new XmlDocument { PreserveWhitespace = true,XmlResolver = null };
        xml.LoadXml(Value(pending,"signedXml"));
        Assert.Equal("INUTILIZAR",xml.GetElementsByTagName("xServ")[0]!.InnerText);
        var signature = new SignedXml(xml);
        signature.LoadXml((XmlElement)xml.GetElementsByTagName("Signature")[0]!);
        Assert.True(signature.CheckSignature());
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = new NpgsqlConnectionStringBuilder(db.Connection).Database,Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT tenant_id,company_id FROM fiscal.invalidation WHERE id=@id",owner);
        cmd.Parameters.AddWithValue("id",input.id);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var scope = new DispatchScope(reader.GetGuid(0),reader.GetGuid(1),storeId,Ids.New(),"SP",true);
        var gateway = new InvalidationGateway(scenario);
        var clock = new DispatchClock();
        var queue = new FiscalQueue(db.Session,gateway,clock);
        Assert.False(await queue.RunOne(scope with { CompanyId = Ids.New() },default));
        Assert.False(await queue.RunOne(scope with { Retail = false },default));
        if (scenario == "crash")
        {
            await Assert.ThrowsAsync<SimulatedCrash>(() => queue.RunOne(scope,default));
            Assert.False(await queue.RunOne(scope,default));
            clock.Time = clock.Time.AddMinutes(3);
            Assert.True(await queue.RunOne(scope,default));
        }
        else Assert.Single(await Task.WhenAll(queue.RunOne(scope,default),queue.RunOne(scope,default)),worked => worked);
        await Call(c,route,input);
        Assert.False(await queue.RunOne(scope,default));
        Assert.Equal(1,gateway.Sends);
        var final = await Call(c,path);
        Assert.Equal(expected,Value(final,"status"));
        await Call(c,route,input with { id = Ids.New() },409);
        await Call(c,reserve,new { documentId = first },409);
        var nextPage = Assert.Single((await Call(c,series+"/gaps?after=1")).GetProperty("items").EnumerateArray());
        Assert.Equal(expected,Value(nextPage,"status"));
        Assert.Equal(input.id,nextPage.GetProperty("invalidationId").GetGuid());
        if (scenario == "ok") Assert.Equal("135260000000003",Value(final,"protocol"));
        Assert.Equal(3,(await Call(c,reserve,new { documentId = Ids.New() },201)).GetProperty("number").GetInt32());
    }
}
