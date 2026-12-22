using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Prepares the store and customer for service intake.</summary>
    private static async Task<(Guid Store, Guid Customer)> Desk(HttpClient c)
    {
        var storeId = (await Call(c,"me")).GetProperty("stores")[0].GetGuid();
        var customerId = await Create(c,"partners",new { personType = "individual", name = "Cliente" });
        return (storeId,customerId);
    }

    /// <summary>Records approval of the active work order estimate.</summary>
    private static async Task ApproveWork(HttpClient c, string path)
    {
        await Call(c,path + "/status",new { status = "diagnosing" });
        await Call(c,path + "/status",new { status = "awaiting_approval" });
        await Call(c,path + "/approval",new { approved = true, approvedByName = "Cliente", channel = "presencial", revision = 1 });
    }

    /// <summary>Checks intake, checklist history and repeated offline submission.</summary>
    [Fact]
    public async Task WorkIntakeChecklistHistoryAndOfflineReplay()
    {
        using var c = await Shop("880012340001");
        var (storeId,customerId) = await Desk(c);
        var questionId = await Create(c,"service-order-questions",new { question = "Liga?", answerType = "yes_no", required = true });
        var template = await Create(c,"contract-templates",new { kind = "service_order", name = "Entrada",
            body = "{{cliente.nome}} · {{os.codigo}} · {{os.equipamentos}}" });
        await Call(c,"../service-orders",new { storeId,customerId },422);
        var body = new { id = Ids.New(),storeId,customerId,offlineAt = DateTimeOffset.UtcNow.AddHours(-1),
            answers = new[] { new { questionId,answer = "yes" } }, reportedIssue = "Ruído",
            equipments = new[] { new { equipmentType = "Veículo", licensePlate = "ABC-1234", mileage = 10000 } } };
        var order = await Call(c,"../service-orders",body,201);
        Assert.Equal(body.id, Id(await Call(c,"../service-orders",body)));
        await Call(c,"../service-orders",body with { reportedIssue = "Outro" },409);
        Assert.Equal("Sim",Value(order.GetProperty("answers")[0],"answer"));
        var path = "../service-orders/" + body.id;
        var asset = Id((await Call(c,"../service-assets?licensePlate=ABC1234"))[0]);
        Assert.Equal(body.id,Id((await Call(c,$"../service-assets/{asset}/history"))[0]));
        (await c.PutAsJsonAsync("../contract-templates/" + template,new { kind = "service_order",name = "Novo",body = "Outro" })).EnsureSuccessStatusCode();
        Assert.Equal("Cliente · OS-000001 · Veículo ABC1234",Value((await Call(c,path+"/print")).GetProperty("contract"),"body"));
        var feed = (await Call(c,"../sync/changes?profile=mobile")).GetProperty("changes").EnumerateArray();
        Assert.Single(feed,x => Value(x,"entity") == "service_order" && Id(x) == body.id);
        using var other = await Shop("880012340002");
        await Call(other,path,status:404);
        Assert.Empty((await Call(other,$"../service-assets/{asset}/history")).EnumerateArray());
        await using var q = db.Source.CreateCommand("""
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname='service' AND c.relkind='r' AND c.relrowsecurity AND c.relforcerowsecurity
            """);
        Assert.Equal(4L,await q.ExecuteScalarAsync());
    }

    /// <summary>Checks single reservation and billing across delivery and warranty service.</summary>
    [Fact]
    public async Task WorkReservesOnceBillsOnceAndSupportsWarranty()
    {
        using var c = await Shop("880012340003");
        var (storeId,customerId) = await Desk(c);
        var tech = Id((await Call(c,"me")).GetProperty("user"));
        var (warehouseId,productId) = await StockItem(c);
        await Adjust(c,warehouseId,productId,5,4);
        var labor = await Create(c,"products",new { name = "Reparo", sku = "LAB",kind = "service",salePrice = 120,unitId = await UnitId(c,"HR") });
        var bank = await AccountFor(c,storeId);
        var paymentMethodId = await Create(c,"payment-methods",new { name = "Pix",kind = "pix",financialAccountId = bank });
        var order = await Call(c,"../service-orders",new { storeId, customerId, warehouseId, technicianId = tech,
            equipments = new[] { new { equipmentType = "Notebook",serialNumber = "SN-1" } },
            items = new object[] { new { productId,quantity = 1 }, new { productId = labor,quantity = 1,commissionPercent = 10 } } },201);
        var id = Id(order);
        var path = "../service-orders/" + id;
        Assert.Equal("140.00",Value(order,"total"));
        await ApproveWork(c,path);
        Assert.Equal("4.0000",Value(await Balance(c,warehouseId,productId),"available"));
        await Call(c,path + "/status",new { status = "in_progress" });
        var done = new { id = Ids.New(),revision = 1,solution = "Reparo",warrantyDays = 30 };
        await Call(c,path + "/complete",done);
        await Call(c,path + "/complete",done);
        Assert.Empty((await Call(c,"../financial-titles")).EnumerateArray());
        Assert.Equal("4.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
        var deliver = new { id = Ids.New(),payments = new[] { new { paymentMethodId,amount = 140 } } };
        // A rejected payment must roll back both the linked sale and its receivable.
        var rejected = deliver with { payments = new[] { new { paymentMethodId = Ids.New(), amount = 140 } } };
        Assert.Equal("not_found", Value(await Call(c, path + "/deliver", rejected, 404), "code"));
        Assert.Empty((await Call(c, "../financial-titles")).EnumerateArray());
        Assert.Equal(JsonValueKind.Null, (await Call(c, path)).GetProperty("salesOrderId").ValueKind);
        Assert.Equal("4.0000", Value(await Balance(c, warehouseId, productId), "quantity"));

        var replies = await Task.WhenAll(c.PostAsJsonAsync(path+"/deliver",deliver),c.PostAsJsonAsync(path+"/deliver",deliver));
        Assert.All(replies,x => x.EnsureSuccessStatusCode());
        Assert.Equal("140.00",await Current(c,bank));
        Assert.Equal("4.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
        var title = Assert.Single((await Call(c,"../financial-titles?sourceType=service_order")).EnumerateArray());
        Assert.Equal(id,title.GetProperty("sourceId").GetGuid());
        Assert.Equal("paid",Value(title,"status"));
        Assert.Equal("12.00",Value((await Call(c,"../reports/technician-commissions"))[0],"released"));
        var linked = (await Call(c,path)).GetProperty("salesOrderId").GetGuid();
        await Call(c,$"../sales-orders/{linked}/cancel",new { reason = "Erro" },409);
        var assetId = order.GetProperty("equipments")[0].GetProperty("assetId").GetGuid();
        await Create(c,"service-orders",new { storeId,customerId,warrantyOf = id,equipments = new[] { new { assetId } } });
        Assert.Equal(2,(await Call(c,$"../service-assets/{assetId}/history")).GetArrayLength());
    }

    /// <summary>Invalidates prior acceptance on revision and retains cancellation evidence.</summary>
    [Fact]
    public async Task WorkNewQuoteInvalidatesAcceptanceAndCancellationRetainsOfflineEvidence()
    {
        using var c = await Shop("880012340004");
        var (storeId,customerId) = await Desk(c);
        var (w,productId) = await StockItem(c);
        await Adjust(c,w,productId,5,4);
        var id = await Create(c,"service-orders",new { storeId, customerId,items = new[] { new { productId,quantity = 1 } } });
        var path = "../service-orders/" + id;
        await ApproveWork(c,path);
        (await c.PutAsJsonAsync(path + "/items",new { items = new[] { new { productId,quantity = 2 } } })).EnsureSuccessStatusCode();
        Assert.Equal("5.0000",Value(await Balance(c,w,productId),"available"));
        await Call(c,path + "/approval",new { approved = true,approvedByName = "Cliente",revision = 1 },409);
        var versions = await Call(c,path + "/quotes");
        Assert.Equal("20.00",Value(versions[0],"total"));
        Assert.Equal("40.00",Value(versions[1],"total"));
        await Call(c,path + "/approval",new { approved = true,approvedByName = "Cliente",revision = 2 });
        await Call(c,path + "/status",new { status = "in_progress" });
        await Call(c,path + "/cancel",new { reason = "Cancelamento" });
        var offline = new { id = Ids.New(),revision = 2,offlineAt = DateTimeOffset.UtcNow.AddMinutes(-5),solution = "Troca local" };
        await Call(c,path + "/complete",offline,202);
        await Call(c,path + "/complete",offline,202);
        Assert.Single((await Call(c,path + "/conflicts")).EnumerateArray());
        Assert.Equal("cancelled",Value(await Call(c,path),"status"));
        Assert.Equal("5.0000",Value(await Balance(c,w,productId),"available"));
        Assert.Empty((await Call(c,"../financial-titles")).EnumerateArray());
    }

    /// <summary>Creates a synthetic image for evidence upload tests.</summary>
    private static byte[] TestPng() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
    /// <summary>Submits work order evidence through the API.</summary>
    private static MultipartFormDataContent Upload(Guid uuid,string kind) => new()
    {
        { new StringContent(uuid.ToString()), "id" },
        { new StringContent(kind), "kind" },
        { new ByteArrayContent(TestPng()), "file", "test.png" }
    };

    /// <summary>Checks that repeated evidence and signed terms cannot duplicate charges.</summary>
    [Fact]
    public async Task WorkPhotosSignaturesAndTermDoNotDuplicateCharges()
    {
        using var c = await Shop("880012340005");
        var (storeId,customerId) = await Desk(c);
        var term = await Create(c,"payment-terms",new { name = "Prazo",installments = new[] {
            new { days = 30,percent = 50 },new { days = 60,percent = 50 } } });
        var id = await Create(c,"service-orders",new { storeId,customerId,otherAmount = 99.99m,paymentTermId = term });
        var path = "../service-orders/" + id;
        var key = Ids.New();
        (await c.PostAsync(path+"/attachments",Upload(key,"before"))).EnsureSuccessStatusCode();
        (await c.PostAsync(path+"/attachments",Upload(key,"before"))).EnsureSuccessStatusCode();
        (await c.PutAsync(path+"/signature",Upload(Ids.New(),"customer"))).EnsureSuccessStatusCode();
        Assert.Equal(2,(await Call(c,path+"/attachments")).GetArrayLength());
        Assert.Equal(TestPng(),await c.GetByteArrayAsync(path+"/attachments/"+key));
        using var other = await Shop("880012340006");
        await Call(other,path+"/attachments/"+key,status:404);
        await Call(c,path+"/status",new { status = "in_progress" });
        await Call(c,path+"/complete",new { solution = "Atendimento" });
        await Call(c,path+"/deliver",new {});
        await Call(c,path+"/deliver",new {},409);
        var parts = await Call(c,"../financial-installments?sourceId="+id);
        Assert.Equal(2,parts.GetArrayLength());
        Assert.Equal("50.00",Value(parts[0],"amount"));
        Assert.Equal("49.99",Value(parts[1],"amount"));
        Assert.Empty((await Call(c,"../financial-transactions")).EnumerateArray());
    }

    /// <summary>Removes the former technician's access after reassignment.</summary>
    [Fact]
    public async Task WorkTechnicianLosesAccessAfterReassignment()
    {
        using var c = await Shop("880012340007");
        var (storeId,customerId) = await Desk(c);
        var role = (await Call(c,"../roles")).EnumerateArray().Single(r => Value(r,"code") == "technician");
        var email = Email("service-tech");
        await Create(c,"users/invitations",new { email, storeIds = new[] { storeId }, roleIds = new[] { Id(role) } });
        using var tech = Client();
        var session = await Call(tech,"invitations/" + await Link(email,"invite") + "/accept",new { name = "Teste",password = Password });
        Use(tech,session);
        var technicianId = Id(session.GetProperty("user"));
        var id = await Create(c,"service-orders",new { storeId,customerId });
        var path = "../service-orders/" + id;
        await Call(tech,path,status:404);
        await Call(c,path+"/assign",new { technicianId });
        await Call(tech,path);
        var key = Ids.New();
        var files = path+"/attachments";
        Assert.Equal(System.Net.HttpStatusCode.Created,(await tech.PostAsync(files,Upload(key,"before"))).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK,(await tech.PostAsync(files,Upload(key,"before"))).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Conflict,(await tech.PostAsync(files,Upload(key,"after"))).StatusCode);
        Assert.Equal(TestPng(),await tech.GetByteArrayAsync(files+"/"+key));
        var page = await Call(tech,"../sync/changes");
        Assert.Contains(page.GetProperty("changes").EnumerateArray(),x => Id(x) == id);
        await Call(c,path+"/assign",new { technicianId = Id((await Call(c,"me")).GetProperty("user")) });
        await Call(tech,path,status:404);
        await Call(tech,files,status:404);
        await Call(tech,files+"/"+key,status:404);
        Assert.Equal(System.Net.HttpStatusCode.NotFound,(await tech.PostAsync(files,Upload(key,"before"))).StatusCode);
        Assert.Single((await Call(c,files)).EnumerateArray());
        Assert.Equal(TestPng(),await c.GetByteArrayAsync(files+"/"+key));
        var changes = await Call(tech,"../sync/changes?since=" + Value(page,"cursor"));
        Assert.Contains(changes.GetProperty("changes").EnumerateArray(),x => Id(x) == id && Value(x,"op") == "delete");
    }
}
