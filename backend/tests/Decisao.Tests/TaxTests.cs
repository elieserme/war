using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Decisao.Infrastructure.References;
using Npgsql;
using System.IO.Compression;
using System.Xml.Linq;
using System.Text.Json;
using System.Net.Http.Json;
using Decisao.Domain;
using Decisao.Domain.Tax;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Prepares the fiscal route and issuer for tax scenarios.</summary>
    private static async Task<string> TaxPath(HttpClient client, string root)
    {
        var path = await FiscalPath(client);
        (await client.PutAsJsonAsync(path,ProfileFor(root))).EnsureSuccessStatusCode();
        return path + "/tax";
    }

    /// <summary>Checks reference alert delivery through the simulated mailbox.</summary>
    private async Task CheckReferenceMail(HttpClient c,ReferenceTarget site,Guid worker,DateTimeOffset now,string path)
    {
        var target = new FiscalTarget(site.TenantId,site.CompanyId,site.StoreId,"refs@example.invalid");
        var config = app.Services.GetRequiredService<IConfiguration>();
        const string prefix = "FiscalAlerts:Targets:0:";
        config[prefix+"TenantId"] = site.TenantId.ToString();
        config[prefix+"CompanyId"] = site.CompanyId.ToString();
        config[prefix+"StoreId"] = site.StoreId.ToString();
        config[prefix+"Recipient"] = target.Recipient;
        var route = await FiscalPath(c)+"/alert-settings";
        var settings = await Call(c,route);
        Assert.DoesNotContain("reference_products",settings.GetProperty("policy").GetProperty("categories").ToString());
        var policy = new FiscalPreferences(0,true,[target.Recipient],"warning",0,0,
            ["reference_products","reference_changes","reference_unavailable"]);
        (await c.PutAsJsonAsync(route,policy)).EnsureSuccessStatusCode();
        var clock = new DispatchClock { Time = now.AddMinutes(5) };
        var sender = new FiscalNotifications(db.Session,clock);
        var protector = TestKeys.CreateProtector(MailMessageData.Purpose);
        // Runs the reference alert scan using the test data protector.
        Task<int> Queue() => sender.Scan(target,worker,x=>protector.Protect(x),default);
        Assert.Equal(new[] { 0,1 },(await Task.WhenAll(Queue(),Queue())).Order());
        var notice = Assert.Single(await Deliver(),x=>x.Recipient==target.Recipient).Alert!;
        Assert.Equal("reference_products",notice.Kind);
        // Builds the queued reference message for inspection.
        Task<System.Net.Mail.MailMessage?> Prepare() =>
            sender.Prepare(target,worker,notice,target.Recipient,"from@example.invalid",default);
        using var message = await Prepare();
        Assert.NotNull(message);
        Assert.Equal(System.Net.Mail.MailPriority.High,message.Priority);
        Assert.Contains("Produtos para conferir · 1",message.Body);
        Assert.DoesNotContain("MON1",message.Body);
        clock.Time = now.AddHours(12);
        Assert.Equal(0,await Queue());
        var catalog = await Call(c,path);
        await Call(c,path,catalog);
        Assert.Null(await Prepare());
    }

    /// <summary>Checks product-specific expiry thresholds and excludes depleted lots.</summary>
    [Fact]
    public async Task SerialBatchExpiryUsesProductOverrideAndSuppressesEmptyStock()
    {
        const string root = "820012370001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root);
        var store = (await Call(c,"me")).GetProperty("stores")[0].GetGuid();
        var warehouse = Id((await Call(c,"../warehouses?isDefault=true"))[0]);
        var categoryId = await Create(c,"product-categories",new { name="Perecíveis" });
        var productId = await Create(c,"products",new { sku="SER",name="Teste",tracking="serial",
            categoryId,salePrice=10,unitId=await UnitId(c) });
        var now = DateTimeOffset.UtcNow;
        var expirationDate = ReferenceHistory.Day(now).AddDays(40);
        object[] serials = [new {code="S1",batchCode="B1",quantity=1,expirationDate},
            new {code="S2",batchCode="B1",quantity=1,expirationDate}];
        await Adjust(c,warehouse,productId,2,4,lots:serials);
        var found = await Call(c,"../stock/lots?batchCode=b1");
        Assert.Equal(2,found.GetArrayLength());
        Assert.All(found.EnumerateArray(),x=>Assert.Equal("B1",Value(x,"batchCode")));
        await Adjust(c,warehouse,productId,-1,status:409,lots:[new {code="S1",batchCode="B2",quantity=1}]);
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = new NpgsqlConnectionStringBuilder(db.Connection).Database,Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT tenant_id,company_id FROM fiscal.issuer WHERE store_id=@store",owner);
        cmd.Parameters.AddWithValue("store",store);
        await using var read = await cmd.ExecuteReaderAsync();
        Assert.True(await read.ReadAsync());
        var target = new FiscalTarget(read.GetGuid(0),read.GetGuid(1),store,"stock@example.invalid");
        var worker = Ids.New();
        var config = app.Services.GetRequiredService<IConfiguration>();
        const string prefix = "FiscalAlerts:Targets:0:";
        config[prefix+"TenantId"] = target.TenantId.ToString();
        config[prefix+"CompanyId"] = target.CompanyId.ToString();
        config[prefix+"StoreId"] = store.ToString();
        config[prefix+"Recipient"] = target.Recipient;
        var route = await FiscalPath(c)+"/alert-settings";
        var options = await Call(c,route+"/expiry-options?term=SER");
        Assert.Equal(productId,Id(Assert.Single(options.GetProperty("products").EnumerateArray())));
        var category = new ExpiryWindow("category",categoryId,45);
        var policy = new FiscalPreferences(0,true,[target.Recipient],"warning",0,0,
            ["stock_expiry"],[category,new ExpiryWindow("product",productId,10)]);
        using var invalid = await c.PutAsJsonAsync(route,policy with {ExpiryWindows=[category,category]});
        Assert.Equal(422,(int)invalid.StatusCode);
        (await c.PutAsJsonAsync(route,policy)).EnsureSuccessStatusCode();
        var sender = new FiscalNotifications(db.Session,new DispatchClock {Time=now});
        var protector = TestKeys.CreateProtector(MailMessageData.Purpose);
        // Runs the expiry notification scan under the test worker identity.
        Task<int> Queue() => sender.Scan(target,worker,x=>protector.Protect(x),default);
        Assert.Equal(0,await Queue());
        (await c.PutAsJsonAsync(route,policy with {Revision=1,ExpiryWindows=[category]})).EnsureSuccessStatusCode();
        Assert.Equal(1,await Queue());
        Assert.Equal(0,await Queue());
        var notice = Assert.Single(await Deliver(),x=>x.Recipient==target.Recipient).Alert!;
        Assert.Equal(2,notice.Count);
        // Builds the queued expiry message for inspection.
        Task<System.Net.Mail.MailMessage?> Prepare() =>
            sender.Prepare(target,worker,notice,target.Recipient,"from@example.invalid",default);
        using var draft = await Prepare();
        Assert.NotNull(draft);
        Assert.Contains("2 lotes",draft.Body);
        await Adjust(c,warehouse,productId,-2,lots:serials);
        Assert.Null(await Prepare());
    }

    /// <summary>Separates reference warnings from actual removals.</summary>
    [Fact]
    public void ReferenceNoticeWarningsAreSeparateAndDoNotReportFalseRemovals()
    {
        var item = new ReferenceEvent(DateTimeOffset.UtcNow,"unavailable",1,0,0,0,0,0,[]);
        Assert.Equal(("reference_unavailable",1),Assert.Single(ReferenceAlerts.Counts(item)));
        Assert.Empty(ReferenceAlerts.Counts(item with { Kind = "checked" }));
        Assert.Equal(("reference_changes",3),Assert.Single(ReferenceAlerts.Counts(
            item with { Kind = "checked",Missing = 2,ExpiringCest = 1 })));
    }

    /// <summary>Checks daily reference deduplication and recovery after source failure.</summary>
    [Fact]
    public async Task ReferenceMonitorRecordsImpactOncePerDayAndRecoversFromOutages()
    {
        const string root = "791012510001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root)+"/references";
        var store = (await Call(c,"me")).GetProperty("stores")[0].GetGuid();
        var unitId = await UnitId(c);
        await Create(c,"products",new { name = "TESTE",sku = "MON1",unitId,salePrice = 10,ncm = "01012100",cest = "0123456" });
        var day = new DateOnly(2026,12,19);
        var code = new TaxReference("01012100",null,"Teste","Fixture",day,null);
        var link = code with { Ncm = "01",Cest = "0123456",Until = day.AddDays(30) };
        await Call(c,path,new ReferenceCatalog(0,true,[code,link]));
        var cs = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DECISAO_TEST_ADMIN"))
            { Database = new NpgsqlConnectionStringBuilder(db.Connection).Database,Pooling = false };
        await using var owner = new NpgsqlConnection(cs.ConnectionString);
        await owner.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT tenant_id,company_id FROM fiscal.issuer WHERE store_id=@store",owner);
        cmd.Parameters.AddWithValue("store",store);
        await using var read = await cmd.ExecuteReaderAsync();
        Assert.True(await read.ReadAsync());
        var target = new ReferenceTarget(read.GetGuid(0),read.GetGuid(1),store);
        var worker = Ids.New();
        var now = new DateTimeOffset(2026,12,19,12,0,0,TimeSpan.Zero);
        // Advances the reference scan against a controlled feed or outage.
        Task<bool> Scan(int hours,TaxReference[]? feed) =>
            ReferenceHistory.Scan(db.Session,target,worker,feed,now.AddHours(hours),CancellationToken.None);
        Assert.True(await Scan(0,null));
        Assert.False(await Scan(0,null));
        TaxReference[] rows = [code with { Description = "Nova" },code with { Ncm = "01012900" }];
        Assert.True(await Scan(1,rows));
        Assert.False(await Scan(2,rows));
        var history = await Call(c,path+"/history");
        Assert.Equal(3,history.GetArrayLength());
        Assert.Equal("saved",history[2].GetProperty("kind").GetString());
        Assert.Equal("unavailable",history[1].GetProperty("kind").GetString());
        Assert.Equal(0,history[1].GetProperty("missing").GetInt32());
        foreach (var field in new[] { "added","changed","expiringCest","productCount" })
            Assert.Equal(1,history[0].GetProperty(field).GetInt32());
        Assert.Equal("MON1",history[0].GetProperty("skus")[0].GetString());
        Assert.Equal(1,(await Call(c,path)).GetProperty("revision").GetInt32());
        await CheckReferenceMail(c,target,worker,now.AddHours(1),path);
        Assert.True(await Scan(24,rows));
        var report = await Call(c,path.Replace("/references","/coverage?destination=SP&recipient=consumer&from=2026-12-19&to=2026-12-19"));
        var trend = report.GetProperty("compliance").GetProperty("evolution");
        Assert.Equal(2,trend.GetArrayLength());
        Assert.Equal(1,trend[0].GetProperty("productCount").GetInt32());
        using var other = await Shop("791012520001");
        await Call(other,path+"/history",null,404);

        var log = path.Replace("/references","/coverage/history");
        // Captures a compliance observation at the specified time offset.
        Task<bool> Capture(int offset) => ComplianceHistory.Capture(db.Session,target,worker,now.AddDays(offset),default);
        Assert.Equal(new[] { false,true },(await Task.WhenAll(Capture(0),Capture(0))).Order());
        var scenario = new Scenario("mei","SP","SP","sale","consumer","01012100",0,"0123456",null);
        await Call(c,path.Replace("/references","/rules"),new { scenario,validFrom = "2026-12-20",reference = "Fixture",
            cfop = "5102",components = new[] { new Component("pis","99",1,0,false) } },201);
        Assert.True(await Capture(1));
        await Create(c,"products",new { name = "SEM NCM",sku = "MON2",unitId,salePrice = 10 });
        Assert.True(await Capture(2));
        var days = await Call(c,log);
        Assert.Equal(3,days.GetArrayLength());
        Assert.Equal(JsonValueKind.Null,days[0].GetProperty("opened").ValueKind);
        Assert.Equal("MON1",days[1].GetProperty("resolvedSkus")[0].GetString());
        Assert.Equal(100m,days[1].GetProperty("percent").GetDecimal());
        Assert.Equal("MON2",days[2].GetProperty("openedSkus")[0].GetString());
        Assert.Equal(50m,days[2].GetProperty("percent").GetDecimal());
        Assert.Equal(2,(await Call(c,log+"?from=2026-12-20")).GetArrayLength());
        await Call(c,log+"?from=2026-12-21&to=2026-12-19",null,422);
        await Call(other,log,null,404);
        using var download = await c.GetAsync(log+"?excel=true&to=2026-12-20");
        download.EnsureSuccessStatusCode();
        using var zip = new ZipArchive(await download.Content.ReadAsStreamAsync());
        using var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = XDocument.Load(sheet).ToString();
        Assert.Contains("MON1",xml);
        Assert.DoesNotContain("MON2",xml);
    }

    /// <summary>Ensures a preview never deletes entries omitted by the source.</summary>
    [Fact]
    public async Task ReferenceImportsPreviewChangesWithoutDeletingMissingCodes()
    {
        const string root = "791012500001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root)+"/references";
        var unitId = await UnitId(c);
        await Create(c,"products",new { name = "TESTE",sku = "REF1",unitId,salePrice = 12,ncm = "01012100",cest = "0123456" });
        var row = new { ncm = "01012100",description = "Anterior",source = "Teste",from = "2019-01-01" };
        await Call(c,path,new { revision = 0,enforce = true,entries = new[] { row,row with { ncm = "19059090" } } });
        const string json = """
            {"Ato":"Teste","Nomenclaturas":[{"Codigo":"01"},
              {"Codigo":"0101.21.00","Descricao":"Nova","Data_Inicio":"01/01/2020","Data_Fim":"31/12/9999"},
              {"Codigo":"0101.29.00","Descricao":"Outra","Data_Inicio":"01/01/2020","Data_Fim":"31/12/9999"}]}
            """;
        // Requests the proposed changes from the reference importer.
        async Task<JsonElement> Preview(string kind,string body)
        {
            using var response = await c.PostAsync(path+"/preview?kind="+kind,new StringContent(body));
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var result = await Preview("ncm",json);
        Assert.Equal(1,result.GetProperty("productCount").GetInt32());
        Assert.Equal("01012100",result.GetProperty("changed")[0].GetProperty("ncm").GetString());
        Assert.Equal("01012900",result.GetProperty("added")[0].GetProperty("ncm").GetString());
        Assert.Equal("19059090",result.GetProperty("missing")[0].GetProperty("ncm").GetString());
        Assert.Equal(1,(await Call(c,path)).GetProperty("revision").GetInt32());
        var catalog = result.GetProperty("catalog");
        Assert.True(catalog.GetProperty("enforce").GetBoolean());
        Assert.Contains(catalog.GetProperty("entries").EnumerateArray(),x => x.GetProperty("until").GetString() == "2019-12-31");
        await Call(c,path,catalog);
        await Call(c,path,catalog,409);
        var repeat = await Preview("ncm",json);
        Assert.Empty(repeat.GetProperty("changed").EnumerateArray());
        Assert.Empty(repeat.GetProperty("added").EnumerateArray());
        const string header = "NCM\tCEST\tDescricao\tAto\tInicio\tFim\n";
        const string line = "01\t01.234.56\tTeste\tFixture\t01/01/2020\t\n";
        var cest = await Preview("cest",header+line);
        Assert.Equal(1,cest.GetProperty("productCount").GetInt32());
        Assert.Equal("0123456",cest.GetProperty("added")[0].GetProperty("cest").GetString());
        using var duplicate = await c.PostAsync(path+"/preview?kind=cest",new StringContent(header+line+line));
        Assert.Equal(422,(int)duplicate.StatusCode);
        using var bad = await c.PostAsync(path+"/preview?kind=ncm",new StringContent("{}"));
        Assert.Equal(422,(int)bad.StatusCode);
    }

    /// <summary>Checks effective dates, overlapping windows, revisions and isolation.</summary>
    [Fact]
    public async Task ReferenceCatalogChecksValidityOverlapRevisionAndScope()
    {
        const string root = "791012480001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root)+"/references";
        using var other = await Shop("791012490001");
        var code = new { ncm = "01012100",cest = (string?)null,description = "Teste",source = "Fixture",
            from = "2020-01-01",until = (string?)null };
        var link = code with { ncm = "01",cest = "0123456" };
        var catalog = new { revision = 0,enforce = true,entries = new[] { code,link } };
        Assert.False((await Call(c,path)).GetProperty("enforce").GetBoolean());
        await Call(c,path,catalog with { entries = new[] { code,code with { from = "2021-01-01" } } },422);
        await Call(c,path,catalog with { entries = new[] { code with { until = "2019-12-31" } } },422);
        await Call(c,path,catalog with { entries = new[] { code,link with { cest = "123" } } },422);
        await Call(c,path,catalog);
        await Call(c,path,catalog,409);
        Assert.Equal(1,(await Call(c,path)).GetProperty("revision").GetInt32());
        await Call(other,path,null,404);
        var otherPath = await TaxPath(other,"791012490001")+"/references";
        Assert.Empty((await Call(other,otherPath)).GetProperty("entries").EnumerateArray());
    }

    /// <summary>Requires operator review of workbook changes and rejects stale product rows.</summary>
    [Fact]
    public async Task ClassificationExcelRequiresReviewAndRejectsStaleRows()
    {
        const string root = "791012470001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root)+"/coverage";
        var unitId = await UnitId(c);
        var id = await Create(c,"products",new { name = "TESTE",sku = "EX1",unitId,salePrice = 10,ncm = "19059090",cest = "1234567" });
        using var download = await c.PostAsJsonAsync(path+"/excel/export",new[] { id });
        download.EnsureSuccessStatusCode();
        var bytes = await download.Content.ReadAsByteArrayAsync();
        // Submits the workbook for a preview without committing changes.
        async Task<JsonElement> Preview(byte[] input)
        {
            using var response = await c.PostAsync(path+"/excel/preview",new ByteArrayContent(input));
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Assert.Equal(1,(await Preview(bytes)).GetProperty("unchanged").GetInt32());
        // Changes an exported workbook cell for the review scenario.
        byte[] Edit(string code)
        {
            using var stream = new MemoryStream();
            stream.Write(bytes);
            stream.Position = 0;
            using (var zip = new ZipArchive(stream,ZipArchiveMode.Update,true))
            {
                var entry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                using var xml = entry.Open();
                var sheet = XDocument.Load(xml);
                var cells = sheet.Descendants(ns+"row").Last().Elements(ns+"c").ToArray();
                cells[7].Descendants(ns+"t").Single().Value = code;
                cells[8].Descendants(ns+"t").Single().Value = "REMOVER";
                xml.Position = 0;
                xml.SetLength(0);
                sheet.Save(xml);
            }
            return stream.ToArray();
        }
        var bad = await Preview(Edit("123"));
        Assert.Equal(2,bad.GetProperty("errors")[0].GetProperty("line").GetInt32());
        Assert.Empty(bad.GetProperty("changes").EnumerateArray());
        var edited = Edit("01012100");
        var fix = (await Preview(edited)).GetProperty("changes")[0].GetProperty("classification");
        Assert.Equal("01012100",fix.GetProperty("ncm").GetString());
        Assert.Equal(JsonValueKind.Null,fix.GetProperty("cest").ValueKind);
        Assert.Equal(1,(await Preview(bytes)).GetProperty("unchanged").GetInt32());
        var references = path.Replace("/coverage","/references");
        var row = new { ncm = "19059090",cest = (string?)null,description = "Teste",source = "Fixture",from = "2020-01-01" };
        var settings = new { revision = 0,enforce = true,entries = new[] { row } };
        await Call(c,references,settings);
        var batch = new[] { new { productId = id,classification = fix } };
        await Call(c,path+"/classifications",batch,422);
        Assert.Equal("ncm_unknown",(await Preview(edited)).GetProperty("errors")[0].GetProperty("code").GetString());
        await Call(c,references,settings with { revision = 1, entries = new[] { row with { ncm = "01012100" } } });
        var linked = new { productId = id,classification = new { productVersion = fix.GetProperty("productVersion").GetUInt32(),
            ncm = "01012100",cest = "0123456",origin = 0 } };
        await Call(c,path+"/classifications",new[] { linked },422);
        var ncm = row with { ncm = "01012100" };
        var link = row with { ncm = "02",cest = "0123456" };
        await Call(c,references,settings with { revision = 2,entries = new[] { ncm,link } });
        await Call(c,path+"/classifications",new[] { linked },422);
        await Call(c,references,new { revision = 3,enforce = true,entries = new object[] {
            ncm,new { ncm = "01",cest = "0123456",description = "Teste",source = "Fixture",from = "2020-01-01",until = "2020-01-02" } } });
        await Call(c,path+"/classifications",new[] { linked },422);
        await Call(c,references,settings with { revision = 4,entries = new[] { ncm,link with { ncm = "01" } } });
        await Call(c,path+"/classifications",new[] { linked });
        Assert.Equal("stale",(await Preview(edited)).GetProperty("errors")[0].GetProperty("code").GetString());
        using var invalid = await c.PostAsync(path+"/excel/preview",new ByteArrayContent([1,2,3]));
        Assert.Equal(422,(int)invalid.StatusCode);
    }

    /// <summary>Checks that revisions leave historical tax descriptions and rates intact.</summary>
    [Fact]
    public async Task TaxHistoryRetainsDescriptionAndRateAfterRevision()
    {
        const string root = "791012340001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root);
        var unitId = await UnitId(c);
        var productId = await Create(c,"products",new { name = "PAO FRANCES",sku = "P1",unitId,salePrice = 10,ncm = "19059090" });
        var scenario = new Scenario("mei","SP","SP","sale","consumer","19059090",0,null,null);
        // Builds a rule revision for the historical calculation scenario.
        object Rule(string start,string? end,decimal rate) => new { scenario, validFrom = start, validUntil = end,
            reference = "Synthetic rate", cfop = "5102", components = new[] { new Component("pis","99",rate,10,true) } };
        var op = Ids.New();
        // Builds a tax assessment using the selected inputs.
        object Request(Guid id,string competence) => new { id, competence, productId,operation = "sale",
            destination = "SP",recipient = "consumer", amounts = new ItemAmounts(10,10,5,2) };
        var first = Request(op,"2026-12-31");
        await Call(c,path+"/rules?expectedVersion=0",Rule("2026-01-01",null,5),201);
        var duplicate = await Call(c,path+"/rules?expectedVersion=0",Rule("2026-02-01",null,8),409);
        Assert.Equal("stale_tax_rule",Value(duplicate,"code"));
        var result = await Call(c,path+"/calculations",first,201);
        var component = result.GetProperty("components")[0];
        Assert.Equal(87.30m,component.GetProperty("basis").GetDecimal());
        Assert.Equal(4.37m,component.GetProperty("amount").GetDecimal());
        await Call(c,path+"/rules?expectedVersion=1",Rule("2027-01-01","2027-03-01",10),201);
        await Call(c,path+"/rules?expectedVersion=1",Rule("2027-04-01",null,20),409);
        Assert.Equal(2,(await Call(c,path+"/rules")).GetArrayLength());
        await Call(c,path+"/rules",Rule("2027-02-01",null,20),409);
        var next = await Call(c,path+"/simulate",Request(Ids.New(),"2027-01-01"));
        Assert.Equal(2,next.GetProperty("rule").GetProperty("version").GetInt32());
        Assert.Equal(8.73m,next.GetProperty("components")[0].GetProperty("amount").GetDecimal());
        var comparison = await Call(c,path+"/compare?compareTo=2027-01-01",first);
        var change = Assert.Single(comparison.GetProperty("changes").EnumerateArray());
        Assert.Equal(4.36m,change.GetProperty("amountDelta").GetDecimal());
        Assert.Equal("changed",Value(change,"status"));
        await Call(c,path+"/compare?compareTo=2026-12-31",first,422);
        var gap = await Call(c,path+"/compare?compareTo=2027-03-01",first,422);
        Assert.Equal("compareTo",Value(gap,"field"));
        await Call(c,path+"/calculations/"+Id(next),status:404);
        await Call(c,path+"/simulate",Request(Ids.New(),"2027-03-01"),422);
        await Call(c,path+"/simulate",Request(Ids.New(),"2025-12-31"),422);
        var laterId = Ids.New();
        await Call(c,path+"/calculations",Request(laterId,"2027-01-01"),201);
        (await c.PutAsJsonAsync("../products/"+productId,new { name = "PAO FRANCES BASICO",sku = "P1",unitId,salePrice = 20 })).EnsureSuccessStatusCode();
        var pending = await Call(c,path+"/simulate",first,422);
        Assert.Equal("ncm",Value(pending,"field"));
        var replay = await Call(c,path+"/calculations",first);
        Assert.Equal("PAO FRANCES",Value(replay.GetProperty("item"),"name"));
        await Call(c,path+"/calculations",Request(op,"2027-01-01"),409);
        var stored = await Call(c,path+"/calculations/"+op);
        Assert.Equal(1,stored.GetProperty("rule").GetProperty("version").GetInt32());
        Assert.Equal(4.37m,stored.GetProperty("components")[0].GetProperty("amount").GetDecimal());
        var history = path+"/calculations";
        var selection = await Call(c,history+"?q=frances&from=2026-12-31&to=2026-12-31&tax=pis");
        var archived = Assert.Single(selection.GetProperty("items").EnumerateArray()).GetProperty("snapshot");
        Assert.Equal(op,Id(archived));
        Assert.Equal("PAO FRANCES",Value(archived.GetProperty("item"),"name"));
        Assert.Empty((await Call(c,history+"?tax=cbs")).GetProperty("items").EnumerateArray());
        Assert.Empty((await Call(c,history+"?q=BASICO")).GetProperty("items").EnumerateArray());
        await Call(c,history+"?from=2027-01-01&to=2026-01-01",status:422);
        await Call(c,history+"?tax=unknown",status:422);
        await Call(c,history+"?page=-1",status:422);
        var pair = history+"/"+op+"/compare/"+laterId;
        var delta = (await Call(c,pair)).GetProperty("changes")[0];
        Assert.Equal(4.36m,delta.GetProperty("amountDelta").GetDecimal());
        await Call(c,history+"/"+op+"/compare/"+op,status:422);
        var export = history+"/"+op+"/export?format=";
        await Call(c,export+"csv",status:422);
        var pdf = await c.GetByteArrayAsync(export+"pdf");
        Assert.StartsWith("%PDF-",System.Text.Encoding.ASCII.GetString(pdf));
        Assert.Contains(Convert.ToHexString("4,37"u8),System.Text.Encoding.ASCII.GetString(pdf));
        using var book = new System.IO.Compression.ZipArchive(new MemoryStream(await c.GetByteArrayAsync(export+"xlsx")));
        using var sheet = book.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = System.Xml.Linq.XDocument.Load(sheet);
        Assert.Contains("PAO FRANCES",xml.Root!.Value);
        Assert.Contains("4.37",xml.Root.Value);
        using var other = await Shop("791012350001");
        await Call(other,history,status:404);
        await Call(other,pair,status:404);
        await Call(other,export+"xlsx",status:404);
        await Call(other,path+"/calculations/"+op,status:404);
    }

    /// <summary>Checks service taxation by municipality and rejects incompatible components.</summary>
    [Fact]
    public async Task TaxServiceSeparatesMunicipalitiesAndRejectsInvalidComponents()
    {
        const string root = "791012360001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root);
        var productId = await Create(c,"products",new { name = "Reparo",kind = "service",sku = "REP",
            unitId = await UnitId(c,"HR"),serviceCode = "140101",salePrice = 100 });
        var scenario = new Scenario("mei","SP","SP","service","consumer","140101",null,null,"3550308");
        // Builds a municipal tax rule for the service scenario.
        object Rule(params Component[] components) => new { scenario, validFrom = "2026-01-01", reference = "Fixture", components };
        var iss = new Component("iss","demo",2,0,false);
        await Call(c,path+"/rules",Rule(iss,iss),422);
        await Call(c,path+"/rules",Rule(iss with { Rate = -1 }),422);
        await Call(c,path+"/rules",Rule(iss with { Tax = "unknown" }),422);
        await Call(c,path+"/rules",Rule(iss with { IncludeFreight = true }),422);
        await Call(c,path+"/rules",Rule(iss),201);
        var request = new { id = Ids.New(),competence = "2026-02-01",operation = "service",productId,
            municipality = "3550308",destination = "SP",recipient = "consumer",amounts = new ItemAmounts(1,100,0,0) };
        var result = await Call(c,path+"/simulate",request);
        Assert.Equal(2m,result.GetProperty("components")[0].GetProperty("amount").GetDecimal());
        await Call(c,path+"/simulate",request with { municipality = "3509502" },422);
        await Call(c,path+"/simulate",request with { amounts = new ItemAmounts(1,100,101,0) },422);
        Assert.Single((await Call(c,path+"/rules")).EnumerateArray());
    }

    /// <summary>Checks exact classification matching and simultaneous assessment retries.</summary>
    [Fact]
    public async Task TaxSimplesMatchesExactClassificationAndConcurrentRetries()
    {
        const string root = "791012370001";
        using var c = Client();
        var doc = Decisao.Api.Common.Validation.Cnpj.WithDigits(root);
        Use(c,await Call(c,"signup",new { company = new { cnpj = doc, legalName = "Demo", tradeName = "Demo",
            taxRegime = "simples_nacional" }, user = new { name = "Teste",email = Email(doc),password = Password,acceptTerms = true } },201));
        var path = await FiscalPath(c);
        (await c.PutAsJsonAsync(path,new { cnpj = doc, state = "SP", municipality = "3550308",
            regime = "simples_nacional", revision = 0 })).EnsureSuccessStatusCode();
        path += "/tax";
        var productId = await Create(c,"products",new { name = "Teste",sku = "TAX1",unitId = await UnitId(c),
            ncm = "19059090",cest = "1234567",salePrice = 12 });
        var scenario = new Scenario("simples_nacional","SP","MG","sale","taxpayer","19059090",0,"1234567",null);
        var input = new { scenario, validFrom = "2027-01-01",reference = "Simulation only",cfop = "6102",
            components = new[] { new Component("icms","102",0,0,false),new Component("cbs","000",1,0,true,"000001") } };
        await Call(c,path+"/rules",input with { cfop = "5102" },422);
        await Call(c,path+"/rules",input,201);
        await Call(c,path+"/rules",input,409);
        var request = new { id = Ids.New(),competence = "2027-01-01",operation = "sale",productId,
            destination = "MG",recipient = "taxpayer",amounts = new ItemAmounts(1,12,0,1) };
        await Call(c,path+"/simulate",request with { recipient = "consumer" },422);
        await Call(c,path+"/rules",input with { validFrom = "2027-02-01", components = new[] {
            new Component("ibs_state","000",2,0,true,"000001"),
            new Component("ibs_city","000",1,0,true,"000001"),
            new Component("cbs","000",2,0,false,"000001") } },201);
        var report = await Call(c,path+"/compare?compareTo=2027-02-01",request);
        var changes = report.GetProperty("changes").EnumerateArray().ToDictionary(x => Value(x,"tax"));
        Assert.Equal(4,changes.Count);
        Assert.Equal("removed",Value(changes["icms"],"status"));
        Assert.Equal("added",Value(changes["ibs_state"],"status"));
        Assert.Equal(System.Text.Json.JsonValueKind.Null,changes["ibs_city"].GetProperty("amountDelta").ValueKind);
        Assert.Equal(0.26m,changes["ibs_state"].GetProperty("after").GetProperty("amount").GetDecimal());
        Assert.Equal(-1m,changes["cbs"].GetProperty("basisDelta").GetDecimal());
        Assert.Equal(0.11m,changes["cbs"].GetProperty("amountDelta").GetDecimal());
        await Call(c,path+"/calculations/"+request.id,status:404);
        var results = await Task.WhenAll(c.PostAsJsonAsync(path+"/calculations",request),c.PostAsJsonAsync(path+"/calculations",request));
        Assert.Equal(new[] { 200,201 },results.Select(r => (int)r.StatusCode).Order());
        var saved = await Call(c,path+"/calculations/"+request.id);
        var lines = saved.GetProperty("components");
        Assert.Equal(12m,lines[0].GetProperty("basis").GetDecimal());
        Assert.Equal(13m,lines[1].GetProperty("basis").GetDecimal());
        Assert.Equal(0.13m,lines[1].GetProperty("amount").GetDecimal());
    }

    /// <summary>Checks that the exported batch represents the reviewed product set.</summary>
    [Fact]
    public async Task TaxBatchComparesCoveredProductsAndExportsTheReviewedResult()
    {
        const string root = "791012380001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root);
        var unitId = await UnitId(c);
        var id = await Create(c,"products",new { name = "Item A",sku = "BA",unitId,salePrice = 10,ncm = "19059090" });
        await Create(c,"products",new { name = "Item B",sku = "BB",unitId,salePrice = 5,ncm = "19059091" });
        await Create(c,"products",new { name = "Item C",sku = "BC",unitId,salePrice = 8 });
        var scenario = new Scenario("mei","SP","SP","sale","consumer","19059090",0,null,null);
        // Constructs a fiscal policy for the batch comparison.
        object Policy(string validFrom,decimal rate) => new { scenario, validFrom,
            reference = "Synthetic batch",cfop = "5102",components = new[] { new Component("pis","99",rate,0,false) } };
        await Call(c,path+"/rules",Policy("2026-01-01",5),201);
        await Call(c,path+"/rules",Policy("2027-01-01",10),201);
        var batch = path+"/batch";
        var item = new { productId = id, quantity = 2.5m };
        var input = new { from = "2026-12-31", to = "2027-01-01",destination = "SP",recipient = "consumer",
            allProducts = false,items = new[] { item } };
        var report = await Call(c,batch,input);
        var data = report.GetProperty("report");
        Assert.Equal(1.25m,data.GetProperty("delta").GetDecimal());
        Assert.Equal(2.5m,data.GetProperty("after").GetDecimal());
        var all = input with { allProducts = true,items = [] };
        var full = await Call(c,batch,all);
        var totals = full.GetProperty("report");
        Assert.Equal(1,totals.GetProperty("covered").GetInt32());
        Assert.Equal(0.50m,totals.GetProperty("delta").GetDecimal());
        var rows = totals.GetProperty("rows").EnumerateArray().ToDictionary(x => Value(x,"sku"));
        Assert.Equal("both",Value(rows["BB"],"issue"));
        Assert.Equal("ncm",Value(rows["BC"],"issue"));
        Assert.Equal(System.Text.Json.JsonValueKind.Null,rows["BB"].GetProperty("delta").ValueKind);
        var export = batch+"?revision="+Value(full,"revision")+"&format=";
        using var pdf = await c.PostAsJsonAsync(export+"pdf",all);
        pdf.EnsureSuccessStatusCode();
        Assert.StartsWith("%PDF",System.Text.Encoding.ASCII.GetString(await pdf.Content.ReadAsByteArrayAsync()));
        using var book = await c.PostAsJsonAsync(export+"xlsx",all);
        book.EnsureSuccessStatusCode();
        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(await book.Content.ReadAsByteArrayAsync()));
        Assert.NotNull(archive.GetEntry("xl/worksheets/sheet1.xml"));
        await Call(c,export+"pdf",input,409);
        await Call(c,batch,input with { items = [item,item] },422);
        await Call(c,batch,input with { to = input.from },422);
        await Call(c,batch,input with { items = [item with { quantity = 0 }] },422);
        Assert.Empty((await Call(c,path+"/calculations")).GetProperty("items").EnumerateArray());
        using var other = await Shop("791012390001");
        await Call(other,batch,input,404);
    }

    /// <summary>Reconciles additions, removals and zero amounts in batch comparisons.</summary>
    [Fact]
    public async Task TaxBatchReconcilesEntriesExitsAndZeroAmounts()
    {
        const string root = "791012400001";
        using var client = await Shop(root);
        var path = await TaxPath(client,root);
        var unitId = await UnitId(client);
        await Create(client,"products",new { name = "Covered",sku = "IMP1",unitId,salePrice = 10,ncm = "19059090" });
        await Create(client,"products",new { name = "Expired",sku = "IMP2",unitId,salePrice = 100,ncm = "19059091" });
        var scenario = new Scenario("mei","SP","SP","sale","consumer","19059090",0,null,null);
        var first = new { scenario, validFrom = "2026-01-01", reference = "Synthetic",cfop = "5102",
            components = new[] { new Component("pis","99",5,0,false),new Component("ipi","99",0,0,false),
                new Component("cofins","99",3,0,false) } };
        await Call(client,path+"/rules",first,201);
        await Call(client,path+"/rules",first with { validFrom = "2027-01-01", components = [
            new Component("pis","99",2,0,false),new Component("cbs","000",8,0,false,"000001")] },201);
        await Call(client,path+"/rules",new { scenario = scenario with { Classification = "19059091" },
            first.validFrom,validUntil = "2027-01-01",first.reference,first.cfop,first.components },201);
        var input = new { from = "2026-12-31",to = "2027-01-01",destination = "SP",recipient = "consumer",
            allProducts = true,items = Array.Empty<object>() };
        var result = await Call(client,path+"/batch",input);
        var report = result.GetProperty("report");
        var impacts = report.GetProperty("impacts").EnumerateArray().ToDictionary(x => Value(x,"tax"));
        Assert.Equal(4,impacts.Count);
        Assert.Equal(1,report.GetProperty("covered").GetInt32());
        Assert.Equal(1,impacts["ipi"].GetProperty("removed").GetInt32());
        Assert.Equal(0m,impacts["ipi"].GetProperty("contribution").GetDecimal());
        Assert.Equal(1,impacts["pis"].GetProperty("retained").GetInt32());
        Assert.Equal(-0.30m,impacts["pis"].GetProperty("contribution").GetDecimal());
        Assert.Equal(-0.30m,impacts["cofins"].GetProperty("contribution").GetDecimal());
        Assert.Equal(1,impacts["cbs"].GetProperty("added").GetInt32());
        Assert.Equal(0.80m,impacts["cbs"].GetProperty("contribution").GetDecimal());
        Assert.Equal(0.20m,report.GetProperty("delta").GetDecimal());
        Assert.Equal(report.GetProperty("delta").GetDecimal(),impacts.Values.Sum(x => x.GetProperty("contribution").GetDecimal()));
        var export = path+"/batch?revision="+Value(result,"revision")+"&format=";
        using var pdf = await client.PostAsJsonAsync(export+"pdf",input);
        pdf.EnsureSuccessStatusCode();
        Assert.Contains(Convert.ToHexString("COFINS"u8),System.Text.Encoding.ASCII.GetString(await pdf.Content.ReadAsByteArrayAsync()));
        using var book = await client.PostAsJsonAsync(export+"xlsx",input);
        book.EnsureSuccessStatusCode();
        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(await book.Content.ReadAsByteArrayAsync()));
        using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = System.Xml.Linq.XDocument.Load(sheet);
        Assert.Contains("Removido",xml.Root!.Value);
        Assert.Contains("CBS",xml.Root.Value);
    }

    /// <summary>Detects gaps between effective windows without reviving expired policies.</summary>
    [Fact]
    public async Task TaxCoverageFindsInteriorGapsAndNeverReactivatesExpiredRules()
    {
        const string root = "791012410001";
        using var c = await Shop(root);
        var path = await TaxPath(c,root);
        var url = path+"/coverage?destination=SP&recipient=consumer";
        var period = url+"&from=2027-01-01&to=2027-03-31";
        Assert.Equal(0,(await Call(c,period)).GetProperty("total").GetInt32());
        var unitId = await UnitId(c);
        await Create(c,"products",new { name = "Continuous",sku = "CC1",unitId,salePrice = 10,ncm = "19059090" });
        await Create(c,"products",new { name = "Gap",sku = "CC2",unitId,salePrice = 10,ncm = "19059091" });
        await Create(c,"products",new { name = "No classification",sku = "CC3",unitId,salePrice = 10 });
        await Create(c,"products",new { name = "Different CEST",sku = "CC4",unitId,salePrice = 10,ncm = "19059090",cest = "1234567" });
        await Create(c,"products",new { name = "Unmatched",sku = "CC5",unitId,salePrice = 10,ncm = "19059092" });
        // Publishes a rule with controlled validity boundaries.
        async Task PublishRule(string ncm,string validFrom,string? validUntil)
        {
            var scenario = new Scenario("mei","SP","SP","sale","consumer",ncm,0,null,null);
            await Call(c,path+"/rules",new { scenario,validFrom,validUntil,reference = "Synthetic",
                cfop = "5102",components = new[] { new Component("pis","99",1,0,false) } },201);
        }
        await PublishRule("19059090","2026-01-01",null);
        await PublishRule("19059090","2027-02-01","2027-04-01");
        await PublishRule("19059091","2027-01-01","2027-02-01");
        await PublishRule("19059091","2027-03-01",null);
        var result = await Call(c,period+"&status=pending");
        Assert.Equal(5,result.GetProperty("total").GetInt32());
        Assert.Equal(4,result.GetProperty("matched").GetInt32());
        Assert.Equal(20m,result.GetProperty("percent").GetDecimal());
        foreach (var code in new[] { "covered","gap","ncm","different_cest","missing" })
            Assert.Equal(1,result.GetProperty("counts").GetProperty(code).GetInt32());
        var gap = Assert.Single((await Call(c,period+"&q=cc2")).GetProperty("items").EnumerateArray());
        Assert.Equal("2027-02-01",Value(gap,"missingFrom"));
        Assert.Equal("2027-02-28",Value(gap,"missingThrough"));
        Assert.Equal("2027-03-01",Value(gap,"nextStart"));
        var expired = await Call(c,url+"&from=2027-04-01&to=2027-04-01&status=expired");
        Assert.Equal("CC1",Value(Assert.Single(expired.GetProperty("items").EnumerateArray()),"sku"));
        var future = await Call(c,url+"&from=2026-12-31&to=2026-12-31&status=future");
        Assert.Equal("CC2",Value(Assert.Single(future.GetProperty("items").EnumerateArray()),"sku"));
        var dashboard = result.GetProperty("compliance");
        Assert.False(dashboard.GetProperty("enforce").GetBoolean());
        Assert.Equal(4,dashboard.GetProperty("severity").GetProperty("critical").GetInt32());
        Assert.Equal(1,dashboard.GetProperty("severity").GetProperty("attention").GetInt32());
        var focus = await Call(c,period+"&status=attention");
        Assert.Equal("CC1",Value(Assert.Single(focus.GetProperty("items").EnumerateArray()),"sku"));
        var regular = await Call(c,url+"&from=2027-01-01&to=2027-01-01&status=regular");
        Assert.Equal(2,regular.GetProperty("matched").GetInt32());
        var ncm = new TaxReference("19059090",null,"Teste","Fixture",new DateOnly(2026,1,1),new DateOnly(2027,3,30));
        await Call(c,path+"/references",new ReferenceCatalog(0,true,[ncm]));
        var issues = await Call(c,period+"&status=reference_expired&q=CC1");
        Assert.Equal("ncm_expired",Value(Assert.Single(issues.GetProperty("items").EnumerateArray()),"reference"));
        var summary = issues.GetProperty("compliance");
        Assert.Equal(2,summary.GetProperty("referenceExpired").GetInt32());
        Assert.Equal(5,summary.GetProperty("severity").GetProperty("critical").GetInt32());
        var boundary = await Call(c,url+"&from=2027-03-30&to=2027-03-30&status=reference_expired");
        Assert.Equal(0,boundary.GetProperty("matched").GetInt32());
        await Call(c,period+"&page=-1",status:422);
        await Call(c,url+"&from=2026-01-01&to=2027-01-02",status:422);
        using var other = await Shop("791012420001");
        await Call(other,period,status:404);
    }

    /// <summary>Checks scoped corrections and rejects edits against an obsolete version.</summary>
    [Fact]
    public async Task TaxCoverageCorrectionsAreScopedVersionedAndRechecked()
    {
        const string root = "791012430001";
        using var c = await Shop(root);
        using var other = await Shop("791012440001");
        var path = await TaxPath(c,root);
        var id = await Create(c,"products",new { name = "Assisted",sku = "ASSIST1",unitId = await UnitId(c),salePrice = 15 });
        var url = path+"/coverage";
        var query = url+"?destination=SP&recipient=consumer&from=2027-01-01&to=2027-01-31";
        var row = (await Call(c,query)).GetProperty("items")[0];
        Assert.Equal("ncm",Value(row,"status"));
        var fix = new { productVersion = row.GetProperty("version").GetUInt32(),ncm = "19059090",cest = (string?)null,origin = 0 };
        var endpoint = url+"/"+id+"/classification";
        await Call(other,endpoint,fix,404);
        await Call(c,endpoint,fix with { ncm = "123" },422);
        await Call(c,endpoint,fix with { origin = 9 },422);
        await Call(c,endpoint,fix with { cest = "123" },422);
        await Call(c,endpoint,fix);
        await Call(c,endpoint,fix with { origin = 1 },409);
        var updated = (await Call(c,query)).GetProperty("items")[0];
        Assert.Equal("missing",Value(updated,"status"));
        Assert.Equal("ASSIST1",Value(updated,"sku"));
        var scenario = new Scenario("mei","SP","SP","sale","consumer","19059090",0,null,null);
        var policy = new { scenario,validFrom = "2027-01-01",validUntil = "2027-02-15",reference = "Synthetic",
            cfop = "5102",components = new[] { new Component("pis","99",1,0,false) } };
        var publish = url+"/"+id+"/rules";
        var request = new { productVersion = updated.GetProperty("version").GetUInt32(),expectedVersion = 0,policy };
        await Call(other,publish,request,404);
        await Call(c,publish,request with { productVersion = fix.productVersion },409);
        await Call(c,publish,request with { policy = policy with { scenario = scenario with { Origin = 1 } } },409);
        await Call(c,publish,request,201);
        await Call(c,publish,request,409);
        var alert = await Call(c,query+"&status=expiring");
        Assert.Equal(1,alert.GetProperty("covered").GetInt32());
        Assert.Equal(1,alert.GetProperty("expiring").GetInt32());
        Assert.Equal("2027-02-15",Value(alert.GetProperty("items")[0],"expiresOn"));
        Assert.Equal(1,alert.GetProperty("rules")[0].GetProperty("version").GetInt32());
        await Call(c,publish,request with { expectedVersion = 1,
            policy = policy with { validFrom = "2027-02-15",validUntil = "2028-01-01" } },201);
        var renewed = await Call(c,query+"&status=expiring");
        Assert.Equal(0,renewed.GetProperty("matched").GetInt32());
        Assert.Equal(0,renewed.GetProperty("expiring").GetInt32());
        Assert.Equal(100m,renewed.GetProperty("percent").GetDecimal());
    }

    /// <summary>Requires every row to pass validation before writing the audited classification batch.</summary>
    [Fact]
    public async Task TaxBatchClassificationChecksEveryVersionBeforeWritingAndAuditsTogether()
    {
        const string root = "791012450001";
        using var c = Client();
        var login = await Call(c,"signup",Signup(Decisao.Api.Common.Validation.Cnpj.WithDigits(root)),201);
        Use(c,login);
        var actor = Id(login.GetProperty("user"));
        var path = await TaxPath(c,root);
        var unitId = await UnitId(c);
        var first = await Create(c,"products",new { name = "First",sku = "BA1",unitId,salePrice = 11 });
        var second = await Create(c,"products",new { name = "Second",sku = "BA2",unitId,salePrice = 23,
            ncm = "19059090",cest = "1234567" });
        var url = path+"/coverage";
        var query = url+"?destination=SP&recipient=consumer&from=2027-01-01&to=2027-01-01";
        var endpoint = url+"/classifications";
        var items = (await Call(c,query)).GetProperty("items").EnumerateArray().ToDictionary(Id);
        var fix = new { productVersion = items[first].GetProperty("version").GetUInt32(),
            ncm = "19059091",cest = (string?)null,origin = 0 };
        var a = new { productId = first,classification = fix };
        var b = new { productId = second,classification = fix with {
            productVersion = items[second].GetProperty("version").GetUInt32(),origin = 1 } };
        using var other = await Shop("791012460001");
        await Call(other,endpoint,new[] { a,b },404);
        await Call(c,endpoint,Array.Empty<object>(),422);
        await Call(c,endpoint,Enumerable.Repeat(a,101).ToArray(),422);
        await Call(c,endpoint,new[] { a,a },422);
        await Call(c,endpoint,new[] { a,b with { productId = Ids.New() } },404);
        await Call(c,endpoint,new[] { a,b with { classification = fix with { ncm = "bad" } } },422);
        var conflict = await Call(c,endpoint,new[] { a,b with { classification = fix with { productVersion = 0 } } },409);
        Assert.Equal(second,Assert.Single(conflict.GetProperty("productIds").EnumerateArray()).GetGuid());
        var unchanged = (await Call(c,query)).GetProperty("items").EnumerateArray().ToDictionary(Id);
        Assert.Equal(fix.productVersion,unchanged[first].GetProperty("version").GetUInt32());
        Assert.Equal("1234567",Value(unchanged[second],"cest"));
        var outcome = await Call(c,endpoint,new[] { a,b });
        Assert.Equal(2,outcome.GetProperty("updated").GetInt32());
        var after = (await Call(c,query)).GetProperty("items").EnumerateArray().ToDictionary(Id);
        Assert.Equal("19059091",Value(after[first],"ncm"));
        Assert.Equal(1,after[second].GetProperty("origin").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null,after[second].GetProperty("cest").ValueKind);
        Assert.Equal("BA2",Value(after[second],"sku"));
        await Call(c,endpoint,new[] { a,b },409);

        await using var conn = await db.Source.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.Parameters.AddWithValue("actor",actor);
        cmd.CommandText = """
            SELECT set_config('app.actor_id', @actor::text, true);
            SELECT set_config('app.tenant_id',tenant_id::text,true),
                   set_config('app.company_id',company_id::text,true) FROM identity.company_user;
            """;
        await cmd.ExecuteNonQueryAsync();
        cmd.CommandText = """
            SELECT changes::text FROM audit.revision WHERE actor_id = @actor
            AND jsonb_array_length(changes) = 2 AND changes->0->>'entity' = 'Product'
            AND changes->1->>'entity' = 'Product' AND changes->0->>'action' = 'Modified'
            """;
        var audit = Assert.IsType<string>(await cmd.ExecuteScalarAsync());
        Assert.Contains(first.ToString(),audit);
        Assert.Contains(second.ToString(),audit);
        Assert.Contains("1234567",audit);
        Assert.Contains("19059091",audit);
    }

    /// <summary>Checks isolation and immutability of fiscal history.</summary>
    [Fact]
    public async Task TaxTablesAreIsolatedAndAppendOnly()
    {
        await using var cmd = db.Source.CreateCommand("""
            SELECT count(*),bool_and(relrowsecurity AND relforcerowsecurity
                AND NOT has_table_privilege(c.oid,'UPDATE,DELETE'))
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'tax' AND c.relkind = 'r'
            """);
        await using var rows = await cmd.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.Equal(2L,rows.GetInt64(0));
        Assert.True(rows.GetBoolean(1));
    }
}
