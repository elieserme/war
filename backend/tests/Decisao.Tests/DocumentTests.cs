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
    /// <summary>Creates the product used as a taxable goods source.</summary>
    private static async Task<Guid> DocumentProduct(HttpClient c) => await Create(c,"products",new {
        name = "PAO FRANCES",sku = "SIM",unitId = await UnitId(c),salePrice = 10,ncm = "19059090",controlsStock = false });

    /// <summary>Prepares a rule for the goods portion of a document.</summary>
    private static async Task GoodsRule(HttpClient c,string path) =>
        await Call(c,path+"/tax/rules",new {
            scenario = new Scenario("mei","SP","SP","sale","consumer","19059090",0,null,null),
            validFrom = "2020-01-01",reference = "Synthetic",cfop = "5102",
            components = new[] { new Component("pis","99",1,0,false) } },201);

    /// <summary>Checks that a preview preserves eligible lines without counting freight twice.</summary>
    [Fact]
    public async Task SalePreviewKeepsValidLinesAndAllocatesFreightOnce()
    {
        const string root = "691012370001";
        using var c = await Shop(root);
        var fiscal = await FiscalPath(c);
        (await c.PutAsJsonAsync(fiscal,ProfileFor(root))).EnsureSuccessStatusCode();
        var (storeId,_,paymentMethodId,_) = await Register(c);
        var productId = await DocumentProduct(c);
        var second = await Create(c,"products",new { name = "OUTRO",sku = "SEG",unitId = await UnitId(c),
            salePrice = 10,ncm = "19059091",controlsStock = false });
        var saleId = await Create(c,"sales-orders",new { storeId,complete = true,freightAmount = 0.01m,
            generalDiscountAmount = 0.02m,items = new[] { new { productId,quantity = 1 },new { productId = second,quantity = 1 } },
            payments = new[] { new { paymentMethodId,amount = 19.99m } } });
        await GoodsRule(c,fiscal);
        var path = fiscal+"/tax/sales/"+saleId+"/preview";
        var context = new { operation = "sale",destination = "SP",recipient = "consumer" };
        var partial = (await Call(c,path,context)).GetProperty("items");
        Assert.Equal(10m,partial[0].GetProperty("tax").GetProperty("gross").GetDecimal());
        Assert.Equal("tax_rule_missing",Value(partial[1].GetProperty("problem"),"code"));
        await Call(c,fiscal+"/tax/rules",new {
            scenario = new Scenario("mei","SP","SP","sale","consumer","19059091",0,null,null),
            validFrom = "2020-01-01",reference = "Synthetic",cfop = "5102",
            components = new[] { new Component("pis","99",1,0,false) } },201);
        var amounts = (await Call(c,path,context)).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("tax").GetProperty("input").GetProperty("amounts")).ToArray();
        Assert.Equal(new[] { 0.01m,0m },amounts.Select(x => x.GetProperty("freight").GetDecimal()));
        Assert.Equal(0.02m,amounts.Sum(x => x.GetProperty("discount").GetDecimal()));
    }

    /// <summary>Checks signature, recovery and cancellation without charging the customer again.</summary>
    [Fact]
    public async Task DocumentSignsRecoversAndCancelsWithNoNewCharge()
    {
        const string root = "691012340001";
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal", TestKeys)));
        using var c = configured.CreateClient();
        c.BaseAddress = new Uri("http://localhost/v1/auth/");
        var doc = Cnpj.WithDigits(root);
        Use(c,await Call(c,"signup",Signup(doc),201));
        var fiscal = await FiscalPath(c);
        (await c.PutAsJsonAsync(fiscal,ProfileFor(root))).EnsureSuccessStatusCode();
        var (storeId,account,paymentMethodId,_) = await Register(c);
        var productId = await DocumentProduct(c);
        var saleId = await Create(c,"sales-orders",new { storeId,complete = true,items = new[] { new { productId,quantity = 2 } },
            payments = new[] { new { paymentMethodId,amount = 20 } } });
        var seriesId = Id(await Call(c,fiscal+"/series",new { model = 65,series = 1,environment = "homologation" },201));
        var docs = fiscal+"/simulation/documents";
        var input = new { id = Ids.New(),saleId,model = "65",seriesId,destination = "SP",recipient = "consumer" };
        var taxes = fiscal+"/tax/sales/"+saleId;
        var context = new { operation = "sale",destination = "SP",recipient = "consumer" };
        var pending = (await Call(c,taxes+"/preview",context)).GetProperty("items")[0];
        Assert.Equal("tax_rule_missing",Value(pending.GetProperty("problem"),"code"));
        await Call(c,docs,input,422);
        Assert.Equal(0,(await Call(c,fiscal)).GetProperty("series")[0].GetProperty("lastNumber").GetInt32());
        await GoodsRule(c,fiscal);
        var preview = (await Call(c,taxes+"/preview",context)).GetProperty("items")[0];
        Assert.Equal("PAO FRANCES",Value(preview.GetProperty("product"),"name"));
        var estimate = preview.GetProperty("tax");
        Assert.Equal(0.20m,estimate.GetProperty("components")[0].GetProperty("amount").GetDecimal());
        await Call(c,fiscal+"/tax/calculations/"+Id(estimate),null,404);
        Assert.Empty((await Call(c,taxes)).EnumerateArray());
        Assert.Equal(0,(await Call(c,fiscal)).GetProperty("series")[0].GetProperty("lastNumber").GetInt32());
        var replies = await Task.WhenAll(c.PostAsJsonAsync(docs,input),c.PostAsJsonAsync(docs,input));
        Assert.Equal(new[] { 200,201 },replies.Select(r => (int)r.StatusCode).Order());
        await Call(c,docs,input with { id = Ids.New() },409);
        var path = docs+"/"+input.id;
        Assert.Equal(input.id,Id(Assert.Single((await Call(c,taxes)).EnumerateArray())));
        var stored = (await Call(c,path)).GetProperty("snapshot").GetProperty("items")[0].GetProperty("tax");
        Assert.Equal(estimate.GetProperty("components").GetRawText(),stored.GetProperty("components").GetRawText());
        var events = path+"/events";
        await Call(c,events,new { id = Ids.New(),action = "sign" },409);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var pfx = SyntheticPfx(doc,password);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(pfx),"file","test.pfx");
        form.Add(new StringContent(password),"password");
        (await c.PutAsync(fiscal+"/certificate",form)).EnsureSuccessStatusCode();
        var sign = new { id = Ids.New(),action = "sign" };
        Assert.Equal("queued",Value(await Call(c,events,sign),"status"));
        await Call(c,events,sign);
        await Call(c,events,sign with { action = "submit" },409);
        var xml = await c.GetStringAsync(path+"/xml");
        var archive = new XmlDocument { PreserveWhitespace = true,XmlResolver = null };
        archive.LoadXml(xml);
        Assert.Equal("TEST_ONLY",archive.DocumentElement!.GetAttribute("purpose"));
        using var cert = X509CertificateLoader.LoadPkcs12(pfx,password,X509KeyStorageFlags.EphemeralKeySet);
        var signed = new SignedXml(archive);
        signed.LoadXml((XmlElement)archive.DocumentElement.LastChild!);
        Assert.True(signed.CheckSignature(cert,true));
        var lost = new { id = Ids.New(),action = "lose_response" };
        Assert.Equal("uncertain",Value(await Call(c,events,lost),"status"));
        await Call(c,events,new { id = Ids.New(),action = "submit" },409);
        Assert.Single((await Call(c,docs+"?status=uncertain")).EnumerateArray());
        var lookup = new { id = Ids.New(),action = "lookup" };
        using var recovered = configured.CreateClient();
        recovered.BaseAddress = c.BaseAddress;
        recovered.DefaultRequestHeaders.Authorization = c.DefaultRequestHeaders.Authorization;
        var accepted = await Call(recovered,events,lookup);
        Assert.StartsWith("SIM-",Value(accepted,"protocol"));
        await Call(c,events,lookup);
        await Call(c,events,new { id = Ids.New(),action = "cancel",reason = "Teste" });
        var detail = await Call(c,path);
        Assert.Equal("cancelled",Value(detail.GetProperty("document"),"status"));
        Assert.Equal(5,detail.GetProperty("events").GetArrayLength());
        Assert.Equal(1,detail.GetProperty("snapshot").GetProperty("number").GetInt32());
        Assert.Equal(xml,await c.GetStringAsync(path+"/xml"));
        Assert.Equal("70.00",await Current(c,account));
        var retry = input with { id = Ids.New() };
        await Call(c,docs,retry,201);
        var next = docs+"/"+retry.id+"/events";
        await Call(c,next,new { id = Ids.New(),action = "sign" });
        Assert.Equal("rejected",Value(await Call(c,next,new { id = Ids.New(),action = "reject",reason = "Fixture" }),"status"));
        await Call(c,next,new { id = Ids.New(),action = "lookup" },409);
        var third = input with { id = Ids.New() };
        await Call(c,docs,third,201);
        var thirdPath = docs+"/"+third.id;
        await Call(c,thirdPath+"/events",new { id = Ids.New(),action = "sign" });
        var submit = new { id = Ids.New(),action = "submit" };
        var auth = await Call(c,thirdPath+"/events",submit);
        Assert.Equal("authorized",Value(auth,"status"));
        await Call(c,thirdPath+"/events",submit);
        Assert.Equal(3,(await Call(c,thirdPath)).GetProperty("snapshot").GetProperty("number").GetInt32());
        using var other = await Shop("691012350001");
        await Call(other,path,status:404);
        await Call(other,taxes,status:404);
        await Call(other,taxes+"/preview",context,404);
    }

    /// <summary>Checks the split between merchandise and labor in a mixed service order.</summary>
    [Fact]
    public async Task DocumentMixedServiceOrderSplitsGoodsFromLabor()
    {
        const string root = "691012360001";
        using var c = await Shop(root);
        var fiscal = await FiscalPath(c);
        (await c.PutAsJsonAsync(fiscal,ProfileFor(root))).EnsureSuccessStatusCode();
        var (storeId,customerId) = await Desk(c);
        var productId = await DocumentProduct(c);
        var labor = await Create(c,"products",new { kind = "service",name = "Reparo",sku = "REP",serviceCode = "140101",
            unitId = await UnitId(c,"HR"),salePrice = 120 });
        var account = await AccountFor(c,storeId);
        var paymentMethodId = await Create(c,"payment-methods",new { name = "Pix",kind = "pix",financialAccountId = account });
        var serviceOrderId = await Create(c,"service-orders",new { storeId,customerId,
            items = new[] { new { productId,quantity = 1 },new { productId = labor,quantity = 1 } } });
        var path = "../service-orders/"+serviceOrderId;
        await Call(c,path+"/status",new { status = "in_progress" });
        await Call(c,path+"/complete",new { solution = "Teste" });
        var delivery = await Call(c,path+"/deliver",new { payments = new[] { new { paymentMethodId,amount = 130 } } });
        await GoodsRule(c,fiscal);
        await Call(c,fiscal+"/tax/rules",new {
            scenario = new Scenario("mei","SP","SP","service","consumer","140101",null,null,"3550308"),
            validFrom = "2020-01-01",reference = "Synthetic",components = new[] { new Component("iss","test",1,0,false) } },201);
        var docs = fiscal+"/simulation/documents";
        var service = new { id = Ids.New(),model = "nfse",serviceOrderId,municipality = "3550308",destination = "SP",recipient = "consumer" };
        var previewPath = fiscal+"/tax/sales/"+delivery.GetProperty("salesOrderId").GetGuid()+"/preview";
        var laborPreview = await Call(c,previewPath,new { operation = "service",service.municipality,service.destination,service.recipient });
        Assert.Equal(1,laborPreview.GetProperty("excluded").GetInt32());
        Assert.Equal(120m,Assert.Single(laborPreview.GetProperty("items").EnumerateArray()).GetProperty("tax").GetProperty("gross").GetDecimal());
        await Call(c,docs,service,201);
        var snapshot = (await Call(c,docs+"/"+service.id)).GetProperty("snapshot");
        Assert.Equal(120m,snapshot.GetProperty("total").GetDecimal());
        Assert.Single(snapshot.GetProperty("items").EnumerateArray());
        var series = await Call(c,fiscal+"/series",new { model = 55,series = 1,environment = "homologation" },201);
        var goods = new { id = Ids.New(),model = "55",seriesId = Id(series),saleId = delivery.GetProperty("salesOrderId").GetGuid(),
            destination = "SP",recipient = "consumer" };
        await Call(c,docs,goods,201);
        Assert.Equal(10m,(await Call(c,docs+"/"+goods.id)).GetProperty("snapshot").GetProperty("total").GetDecimal());
        Assert.Equal("130.00",await Current(c,account));
    }

    /// <summary>Ensures the national service declaration excludes merchandise amounts.</summary>
    [Theory]
    [InlineData("mei","691012380001","2")]
    [InlineData("simples_nacional","691012390001","3")]
    public async Task NationalDpsSignsOnlyTheServiceShare(string regime,string root,string expected)
    {
        using var configured = app.WithWebHostBuilder(b => b.UseSetting("Fiscal:EnableSefinRestricted","true")
            .UseSetting("Mail:EnableRestrictedNfse","true").UseSetting("Mail:RestrictedRecipient","fiscal@example.invalid").ConfigureServices(s =>
            s.AddKeyedSingleton<IDataProtectionProvider>("fiscal", TestKeys)));
        using var c = configured.CreateClient();
        c.BaseAddress = new Uri("http://localhost/v1/auth/");
        var cnpj = Cnpj.WithDigits(root);
        Use(c,await Call(c,"signup",new { company = new { cnpj,legalName = "Demo",tradeName = "Demo",taxRegime = regime },
            user = new { name = "Teste",email = Email(cnpj),password = Password,acceptTerms = true } },201));
        var fiscal = await FiscalPath(c);
        (await c.PutAsJsonAsync(fiscal,new { cnpj,state = "SP",municipality = "3550308",regime,serviceProvider = "national",revision = 0 })).EnsureSuccessStatusCode();
        var (storeId,customerId) = await Desk(c);
        var productId = await DocumentProduct(c);
        var labor = await Create(c,"products",new { kind = "service",name = "Reparo",sku = "REP",serviceCode = "140101",
            unitId = await UnitId(c,"HR"),salePrice = 120 });
        var account = await AccountFor(c,storeId);
        var paymentMethodId = await Create(c,"payment-methods",new { name = "Pix",kind = "pix",financialAccountId = account });
        var serviceOrderId = await Create(c,"service-orders",new { storeId,customerId,
            items = new[] { new { productId,quantity = 1 },new { productId = labor,quantity = 1 } } });
        var path = "../service-orders/"+serviceOrderId;
        await Call(c,path+"/status",new { status = "in_progress" });
        await Call(c,path+"/complete",new { solution = "Teste" });
        var delivery = await Call(c,path+"/deliver",new { payments = new[] { new { paymentMethodId,amount = 130 } } });

        await Call(c,fiscal+"/tax/rules",new {
            scenario = new Scenario(regime,"SP","SP","service","consumer","140101",null,null,"3550308"),
            validFrom = "2020-01-01",reference = "Synthetic",components = new[] { new Component("iss","test",1,0,false) } },201);
        var docs = fiscal+"/simulation/documents";
        var service = new { id = Ids.New(),model = "nfse",serviceOrderId,municipality = "3550308",destination = "SP",recipient = "consumer" };
        var previewPath = fiscal+"/tax/sales/"+delivery.GetProperty("salesOrderId").GetGuid()+"/preview";
        var laborPreview = await Call(c,previewPath,new { operation = "service",service.municipality,service.destination,service.recipient });
        Assert.Equal(1,laborPreview.GetProperty("excluded").GetInt32());
        Assert.Equal(120m,Assert.Single(laborPreview.GetProperty("items").EnumerateArray()).GetProperty("tax").GetProperty("gross").GetDecimal());
        await Call(c,docs,service,201);
        var snapshot = (await Call(c,docs+"/"+service.id)).GetProperty("snapshot");
        Assert.Equal(120m,snapshot.GetProperty("total").GetDecimal());
        Assert.Single(snapshot.GetProperty("items").EnumerateArray());
        var item = docs+"/"+service.id;
        var dps = item+"/dps";
        var input = new { id = Ids.New(),series = 12,number = 345,assessmentMode = regime == "mei" ? (int?)null : 1 };
        await Call(c,dps,input with {series=90000},422);
        await Call(c,dps,input with {assessmentMode=3},422);
        await Call(c,dps,input,409);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(SyntheticPfx(cnpj,password)),"file","test.pfx");
        form.Add(new StringContent(password),"password");
        (await c.PutAsync(fiscal+"/certificate",form)).EnsureSuccessStatusCode();
        Assert.Equal("dps_signed",Value(await Call(c,dps,input),"status"));
        await Call(c,dps,input);
        await Call(c,dps,input with {number=346},409);
        await Call(c,item+"/events",new {id=Ids.New(),action="submit"},409);
        var xml = new XmlDocument {PreserveWhitespace=true,XmlResolver=null};
        xml.LoadXml(await c.GetStringAsync(item+"/xml"));
        var check = new SignedXml(xml);
        check.LoadXml((XmlElement)xml.DocumentElement!.LastChild!);
        Assert.True(check.CheckSignature());
        // Reads the named element from the signed declaration.
        string Tag(string tag) => xml.GetElementsByTagName(tag)[0]!.InnerText;
        Assert.Equal("DPS",xml.DocumentElement.LocalName);
        Assert.Equal("1.02",xml.DocumentElement.GetAttribute("versao"));
        Assert.Equal("2",Tag("tpAmb"));
        Assert.Equal(expected,Tag("opSimpNac"));
        Assert.Equal("140101",Tag("cTribNac"));
        Assert.Equal("120.00",Tag("vServ"));
        Assert.Equal("Reparo",Tag("xDescServ"));
        Assert.Equal(regime == "mei" ? 0 : 1,xml.GetElementsByTagName("regApTribSN").Count);
        Assert.Equal("130.00",await Current(c,account));
        var nextSale = await Create(c,"sales-orders",new { storeId,complete=true,customerDocument="12345678909",
            items=new[] {new {productId=labor,quantity=1}}, generalDiscountAmount=5,
            payments=new[] {new {paymentMethodId,amount=115}} });
        var second = new {id=Ids.New(),saleId=nextSale,service.model,service.municipality,service.destination,service.recipient};
        await Call(c,docs,second,201);
        var next = docs+"/"+second.id;
        await Call(c,next+"/dps",input with {id=Ids.New()},409);
        await Call(c,next+"/xml",status:404);
        var sign = input with {id=Ids.New(),number=346};
        var replies = await Task.WhenAll(c.PostAsJsonAsync(next+"/dps",sign),c.PostAsJsonAsync(next+"/dps",sign));
        foreach (var reply in replies) { Assert.Equal(200,(int)reply.StatusCode); reply.Dispose(); }
        xml.LoadXml(await c.GetStringAsync(next+"/xml"));
        Assert.Equal("12345678909",Tag("CPF"));
        Assert.Equal("5.00",Tag("vDescIncond"));
        Assert.Equal("120.00",Tag("vServ"));
        Assert.Equal("245.00",await Current(c,account));
        using var other = await Shop(regime == "mei" ? "691012400001" : "691012410001");
        await Call(other,next+"/xml",status:404);
        await Call(other,next+"/dps",sign,404);
        await ExerciseSefin(c,other,fiscal,storeId,second.id,nextSale,regime=="mei",configured.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>());
        Assert.Equal("245.00",await Current(c,account));
        if (regime=="mei")
        {
            var cash=await Create(c,"financial-accounts",new {storeId,name="Caixa",kind="cash",openingBalance=150});
            await Create(c,"cash-sessions/open",new {storeId,financialAccountId=cash,openingAmount=150});
            var order=await Call(c,"../sales-orders/"+nextSale);
            var refund=new {id=Ids.New(),reason="Devolução após cancelamento fiscal",
                items=new[] {new {saleItemId=Id(FirstLine(order)),quantity=1}}};
            await Call(c,"../sales-orders/"+nextSale+"/returns",refund,201);
            await Call(c,"../sales-orders/"+nextSale+"/returns",refund);
            Assert.Equal("35.00",await Current(c,cash));
            Assert.Equal("245.00",await Current(c,account));
        }
        else
        {
            await Call(c,"../sales-orders/"+nextSale+"/cancel",new {reason="Estorno após cancelamento fiscal"});
            Assert.Equal("130.00",await Current(c,account));
        }
    }

    /// <summary>Checks tenant isolation and prevents edits to historical fiscal evidence.</summary>
    [Fact]
    public async Task DocumentStorageIsScopedAndHistoryCannotBeEdited()
    {
        await using var cmd = db.Source.CreateCommand("""
            SELECT count(*),bool_and(relrowsecurity AND relforcerowsecurity),
              has_column_privilege('simulation.document','snapshot','UPDATE'),
              has_table_privilege('simulation.document_event','UPDATE,DELETE'),
              has_table_privilege('simulation.return_document','UPDATE,DELETE')
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname='simulation' AND c.relkind='r'
            """);
        await using var rows = await cmd.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.Equal(3L,rows.GetInt64(0));
        Assert.True(rows.GetBoolean(1));
        Assert.False(rows.GetBoolean(2));
        Assert.False(rows.GetBoolean(3));
        Assert.False(rows.GetBoolean(4));
    }
}
