using System.Text.Json;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using Decisao.Api.Common.Validation;
using Decisao.Nfce;
using Decisao.Domain;
using Decisao.Domain.Tax;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Exercises out-of-order terminal transfer, recovery and financial effects through the API.</summary>
    [Theory]
    [InlineData("desktop","791044110001",null)]
    [InlineData("mobile","791044120001","12345678909")]
    [InlineData("mobile","791044180001",null,"mismatch")]
    [InlineData("desktop","791044160001",null,"225")]
    [InlineData("mobile","791044170001",null,"656")]
    [InlineData("desktop","791044190001",null,"lost","store_credit")]
    [InlineData("desktop","791044200001",null,"lost","bank_slip")]
    public async Task OfflineNfceHandoff(string channel,string root,string? cpf,string scenario = "lost",string? deferred = null)
    {
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal",TestKeys)));
        using var c = configured.CreateClient();
        var (fiscal,central) = await PrepareReturns(c,root);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfx = SyntheticPfx(Cnpj.WithDigits(root),password);
        using var cert = X509CertificateLoader.LoadPkcs12(pfx,password,X509KeyStorageFlags.EphemeralKeySet);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(pfx),"file","test.pfx");
        form.Add(new StringContent(password),"password");
        (await c.PutAsync(fiscal+"/certificate",form)).EnsureSuccessStatusCode();
        var (storeId,cash,paymentMethodId,_) = await Register(c);
        var productId = await DocumentProduct(c);
        await Call(c,fiscal+"/tax/rules",new { scenario = new Scenario("mei","SP","SP","sale","consumer","19059090",0,null,null),
            validFrom = "2020-01-01",reference = "Synthetic",cfop = "5102",
            components = new[] { new Component("icms","102",0,0,false),new Component("pis","07",0,0,false),
                new Component("cofins","07",0,0,false) } },201);
        var terminalId = Ids.New();
        var seriesId = Id(await Call(c,fiscal+"/series",new { terminalId,model = 65,series = 17,environment = "homologation" },201));
        var endpoint = fiscal+"/homologation/nfce/contingencies";
        var profileUrl = fiscal+"/series/"+seriesId+"/offline-profile";
        await Call(c,fiscal+"/series/"+central+"/offline-profile",status:422);
        var profile = (await c.GetFromJsonAsync<OfflineProfile>(profileUrl))!;
        var catalog = await Call(c,fiscal+"/homologation/nfce/catalog",new[]{productId});
        var template = catalog.GetProperty("items").GetProperty(productId.ToString()).Deserialize<RetailItem>(JsonSerializerOptions.Web)!;
        var now = DateTimeOffset.UtcNow;
        var offline = new Contingency(now.AddMinutes(-1),"Falha no acesso a internet");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName,"local.db");
            var pos = new OfflineRegister(file,profile);
            // Builds a fresh sale using the test issuer's catalog snapshot.
            CashSale Sale() => new(Ids.New(),now,cpf,20,[template with { Price = 10,Quantity = 2 }]);
            var first = Sale();
            var count = deferred == "store_credit" ? 2 : 1;
            var second = deferred == null ? Sale() : Sale() with {
                Payments = [new(Ids.New(),"cash",5,10,1),new(Ids.New(),deferred,15,15,count)]
            };
            Assert.Empty(pos.Pending());
            var one = pos.Issue(first,ReturnStreet,offline,cert);
            var two = pos.Issue(second,ReturnStreet,offline,cert);
            Assert.Equal(1,one.Number);
            Assert.Equal(2,two.Number);
            pos = new OfflineRegister(file,profile);
            Assert.Equal(one,pos.Issue(first,ReturnStreet,offline,cert));
            Assert.Throws<InvalidOperationException>(() => pos.Issue(first with { Total = 1 },ReturnStreet,offline,cert));
            // Restart deserializes payment arrays. Compare archived values, not array references.
            // Compares the complete archived payload across SQLite deserialization.
            static void SameNote(OfflineNote expected,OfflineNote actual) =>
                Assert.True(JsonSerializer.Serialize(expected) == JsonSerializer.Serialize(actual),
                    "Archived NFC-e differs from the original.");
            Assert.Collection(pos.Pending(),item => SameNote(one,item),item => SameNote(two,item));
            var xml = XElement.Parse(one.SignedXml);
            // Reads a single field from the contingency XML.
            string Field(string name) => xml.Descendants(xml.Name.Namespace+name).Single().Value;
            Assert.Equal("9",Field("tpEmis"));
            Assert.Equal(offline.Reason,Field("xJust"));
            var key = xml.Element(xml.Name.Namespace+"infNFe")!.Attribute("Id")!.Value[3..];
            Assert.Equal('9',key[34]);
            var parts = Field("qrCode").Split("?p=")[1].Split('|');
            Assert.Equal(8,parts.Length);
            Assert.Equal(key,parts[0]);
            Assert.Equal("20.00",parts[4]);
            Assert.Equal(cpf == null ? "" : "2",parts[5]);
            Assert.Equal(cpf ?? "",parts[6]);
            using var rsa = cert.GetRSAPublicKey();
            Assert.True(rsa!.VerifyData(Encoding.UTF8.GetBytes(string.Join('|',parts[..7])),
                Convert.FromBase64String(parts[7]),HashAlgorithmName.SHA1,RSASignaturePadding.Pkcs1));
            var print = ContingencyDanfe.Html(one);
            Assert.Contains("Pendente de autorização",print);
            Assert.Contains("data:image/png;base64,",print);
            Assert.Contains(key,print);
            await Call(c,endpoint,one,404);
            foreach (var sale in new[] { first,second }.Where(x => x.Payments == null))
                await Call(c,"../sales-orders",new { id = sale.SaleId,storeId,channel,offlineAt = now,complete = true,
                    customerDocument = cpf,items = new[] { new { productId,quantity = "2.0000",unitPrice = "10.00",discountPercent = "0.00" } },
                    generalDiscountAmount = "0.00",payments = new[] { new { paymentMethodId,amount = "20.00",installments = 1 } } },201);
            var open = "../financial-installments?status=open&sourceId="+second.SaleId;
            if (second.Payments is { } lines)
            {
                var customerId = await Create(c,"partners",new { name = "Teste",personType = "individual" });
                var method = await Create(c,"payment-methods",new { name = "Prazo",kind = deferred,
                    generatesReceivable = true,maxInstallments = 2 });
                var installments = Enumerable.Range(1,count).Select(i => new { days = i*15,percent = 100/count }).ToArray();
                var paymentTermId = await Create(c,"payment-terms",new { name = "Prazo",installments });
                var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(now.UtcDateTime,"America/Sao_Paulo"));
                var schedule = installments.Select(x => new { paymentTermId,name = "Prazo",
                    dueDate = date.AddDays(x.days),amount = 15m/count }).ToArray();
                var request = new { id = second.SaleId,storeId,channel,offlineAt = now,complete = true,customerId,
                    conditions = new { paymentTermId },items = new[] { new { productId,quantity = 2,unitPrice = 10 } },
                    payments = new object[] { new { id = lines[0].Id,paymentMethodId,amount = 5,receivedAmount = 10 },
                        new { id = lines[1].Id,paymentMethodId = method,amount = 15,installments = count,schedule } } };
                await Call(c,"../sales-orders",request,201);
                Assert.Equal(second.SaleId,Id(await Call(c,"../sales-orders",request)));
                Assert.Equal("75.00",await Current(c,cash));
                var dues = await Call(c,open);
                Assert.Equal(count,dues.GetArrayLength());
                for (var i=0;i<count;i++)
                {
                    Assert.Equal(schedule[i].dueDate,DateOnly.Parse(Value(dues[i],"dueDate")));
                    Assert.Equal(count == 2 ? "7.50" : "15.00",Value(dues[i],"amount"));
                }
            }
            var balance = await Current(c,cash);
            await Call(c,endpoint,one with { TerminalId = Ids.New() },422);
            await Call(c,endpoint,one with { SignedXml = one.SignedXml+" " },409);
            await Call(c,endpoint,two,201);
            var numbers = fiscal+"/series/"+seriesId;
            var hole = Assert.Single((await Call(c,numbers+"/gaps")).GetProperty("items").EnumerateArray());
            Assert.Equal("awaiting_terminal",Value(hole,"status"));
            Assert.Equal(1,hole.GetProperty("number").GetInt32());
            await Call(c,numbers+"/invalidations",new { id = Ids.New(),year = now.Year,first = 1,last = 1,
                reservations = Array.Empty<Guid>(),reason = "Teste de proteção do terminal" },409);
            await Call(c,endpoint,one with { Number = 2 },409);
            await Call(c,endpoint,one,201);
            Assert.Empty((await Call(c,numbers+"/gaps")).GetProperty("items").EnumerateArray());
            var replay = await Call(c,endpoint,one);
            Assert.Equal("validated",Value(replay,"status"));
            Assert.Equal(one.SignedXml,await c.GetStringAsync(fiscal+"/simulation/documents/"+one.Id+"/xml"));
            Assert.False(pos.Acknowledge(one.SaleId,two.Digest));
            Assert.True(pos.Acknowledge(one.SaleId,Value(replay,"digest")));
            SameNote(two,Assert.Single(pos.Pending()));
            Assert.Equal(two.Id,(await pos.TransferAsync(c,two.SaleId)).Id);
            Assert.Empty(pos.Pending());
            Assert.Equal(2,(await c.GetFromJsonAsync<OfflineProfile>(profileUrl))!.LastNumber);
            Assert.Equal(balance,await Current(c,cash));
            var path = fiscal+"/homologation/dispatches/"+two.Id;
            Assert.Equal("SP65",Value(await Call(c,path),"authorizer"));
            await Call(c,path+"/receipt",status:404);
            var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
                { Database = new NpgsqlConnectionStringBuilder(db.Connection).Database,Pooling = false };
            await using var owner = new NpgsqlConnection(cs.ConnectionString);
            await owner.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT tenant_id,company_id FROM fiscal.dispatch WHERE document_id=@id",owner);
            cmd.Parameters.AddWithValue("id",two.Id);
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            var scope = new DispatchScope(reader.GetGuid(0),reader.GetGuid(1),storeId,Ids.New(),"SP",true);
            var clock = new DispatchClock();
            var transport = new TestAuthorizer(scenario,"homologacao.nfce.fazenda.sp.gov.br");
            var queue = new FiscalQueue(db.Session,transport,clock);
            Assert.False(await queue.RunOne(scope with { Retail = false },default));
            var issues = fiscal+"/homologation/nfce/issues";
            var action = path+"/recheck";
            var input = new { id = Ids.New(),reason = "Conferência de autorização após falha de conexão" };
            await Call(c,action,input,409);
            for (var i=0;i<20 && await queue.RunOne(scope,default);i++) clock.Time = clock.Time.AddHours(1);
            if (scenario is "225" or "656")
            {
                var state = await Call(c,path);
                Assert.Equal(scenario == "225" ? "rejected" : "review",Value(state,"status"));
                var monitored=await Call(c,fiscal+"/monitor?model=65&filter="+Value(state,"status"));
                Assert.Contains(monitored.GetProperty("items").EnumerateArray(),row=>Id(row)==two.Id &&
                    Value(row,"state")==Value(state,"status") && Value(row,"stage")=="issue");
                Assert.Equal(scenario,Value(state,"code"));
                Assert.False(state.GetProperty("canRecheck").GetBoolean());
                await Call(c,action,input,409);
                await Call(c,path+"/receipt",status:404);
                Assert.False(await queue.RunOne(scope,default));
                Assert.Equal(2,transport.Sends);
                Assert.Equal(0,transport.Lookups);
                Assert.Equal(balance,await Current(c,cash));
                return;
            }
            if (scenario == "mismatch")
            {
                var rows = (await Call(c,issues)).GetProperty("items");
                Assert.Equal(2,rows.GetArrayLength());
                Assert.True(rows[0].GetProperty("canRecheck").GetBoolean());
                Assert.Single((await Call(c,issues+"?after="+Value(rows[0],"documentId"))).GetProperty("items").EnumerateArray());
                Assert.Equal("review",Value(await Call(c,path),"status"));
                await Call(c,action,new { input.id,reason = " " },422);
                var responses = await Task.WhenAll(c.PostAsJsonAsync(action,input),c.PostAsJsonAsync(action,input));
                Assert.Equal(new[] { 200,202 },responses.Select(x => (int)x.StatusCode).Order());
                foreach (var response in responses) response.Dispose();
                await Call(c,action,new { input.id,reason = "Justificativa modificada" },409);
                await Call(c,action,new { id = Ids.New(),input.reason },409);
                Assert.Equal("lookup",Value(await Call(c,path),"status"));
                var restored = new TestAuthorizer("direct","homologacao.nfce.fazenda.sp.gov.br");
                var recovery = new FiscalQueue(db.Session,restored,clock);
                Assert.True(await recovery.RunOne(scope,default));
                Assert.False(await recovery.RunOne(scope,default));
                Assert.Equal(0,restored.Sends);
                Assert.Equal(0,restored.Checks);
                Assert.Equal(1,restored.Lookups);
                await Call(c,action,input);
                Assert.Single((await Call(c,issues)).GetProperty("items").EnumerateArray());
                var detail = await Call(c,fiscal+"/simulation/documents/"+two.Id);
                Assert.Single(detail.GetProperty("events").EnumerateArray(),e => Value(e,"action") == "recheck_sp65");
                Assert.Equal(balance,await Current(c,cash));
                Assert.Equal(2,(await c.GetFromJsonAsync<OfflineProfile>(profileUrl))!.LastNumber);
            }
            Assert.Equal(2,transport.Sends);
            if (scenario == "lost") Assert.Equal(2,transport.Lookups);
            await Call(c,action,new { id = Ids.New(),input.reason },409);
            Assert.Equal("authorized",Value(await Call(c,path),"status"));
            Assert.Equal(two.SignedXml,Value(await Call(c,path+"/receipt"),"signedXml"));
            if (scenario == "lost")
            {
                await ExerciseCancellation(c,scope,path,two,cash,channel == "desktop",cert);
                if (deferred != null) Assert.Empty((await Call(c,open)).EnumerateArray());
                var delayed = fiscal+"/homologation/dispatches/"+one.Id+"/cancellation";
                var request = new { id = Ids.New(),reason = "Pedido em fila sem saída de mercadoria",goodsNotDispatched = true };
                await Call(c,delayed,request,202);
                var expired = new DispatchClock { Time = DateTimeOffset.UtcNow.AddMinutes(31) };
                var gateway = new CancelTransport(false);
                var worker = new FiscalQueue(db.Session,gateway,expired);
                Assert.True(await worker.RunOne(scope,default));
                Assert.False(await worker.RunOne(scope,default));
                Assert.Equal(0,gateway.Sends);
                var issue = Assert.Single((await Call(c,issues)).GetProperty("items").EnumerateArray());
                Assert.Equal("review",Value(issue,"cancelStatus"));
                Assert.Equal("window_expired",Value(issue,"cancelCode"));
                await Call(c,"../sales-orders/"+one.SaleId+"/cancel",new { request.reason },409);
            }
        }
        finally { directory.Delete(true); }
    }
}
