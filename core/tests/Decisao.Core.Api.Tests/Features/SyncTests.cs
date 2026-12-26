using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Decisao.Core.Api.Features.Sync;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Sync of offline clients: changes feed, offline writes, devices, SSE events, silent push, store scope.</summary>
[Collection("api")]
public sealed partial class SyncTests(ApiFixture fixture)
{
    static SyncTests()
    {
        SyncFeed.Settle = TimeSpan.Zero;
        SyncEvents.Gather = TimeSpan.FromMilliseconds(50);
        SyncEvents.Ping = TimeSpan.FromMilliseconds(300);
        Pusher.Gather = TimeSpan.FromMilliseconds(50);
    }

    private TestApi Api => fixture.Api;

    private static string Now(TimeSpan offset) => DateTime.UtcNow.Add(offset).ToString("yyyy-MM-ddTHH:mm:ssZ");

    private async Task<string> Stocked(Session o, string sku, string price)
    {
        var id = await Api.Create(o, "/v1/products", new
        {
            sku, name = "Produto " + sku, unitId = (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id"), salePrice = price,
        });
        var warehouse = (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = warehouse, reason = "initial", items = new[] { new { productId = id, quantity = "10", unitCost = "4" } },
        }, o)).Expect(201);
        return id;
    }

    private async Task<string> Cash(Session o) => (await Api.Get("/v1/payment-methods?kind=cash", o)).Expect(200)[0].S("id");

    private async Task<string> CashAccount(Session o) =>
        (await Api.Get("/v1/payment-methods?kind=cash", o)).Expect(200)[0].S("financialAccountId");

    private async Task<string> Store(Session o) => (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");

    private async Task<string> OpenCash(Session o, string opening) => (await Api.Post("/v1/cash-sessions/open", new
    {
        storeId = await Store(o), financialAccountId = await CashAccount(o), openingAmount = opening,
    }, o)).Expect(201).S("id");

    private async Task<JsonObject> Sale(Session o, string product, string quantity) => new()
    {
        ["storeId"] = await Store(o), ["items"] = new JsonArray(new JsonObject { ["productId"] = product, ["quantity"] = quantity }),
    };

    private static JsonArray Paid(string method, string amount) => [new JsonObject { ["paymentMethodId"] = method, ["amount"] = amount }];

    private async Task<string> Available(Session o, string product) =>
        (await Api.Get("/v1/stock/balances?productId=" + product, o)).Expect(200)[0].S("available");

    private static JsonObject Device(string platform, int pending, string? pushToken = null)
    {
        var device = new JsonObject { ["platform"] = platform, ["name"] = "Celular", ["appVersion"] = "1.0.0", ["pending"] = pending };
        if (pushToken is not null)
            device["pushToken"] = pushToken;
        return device;
    }

    private async Task<(List<JsonNode> Changes, string Cursor)> FetchChanges(Session session, string since, int limit, string extra = "")
    {
        var all = new List<JsonNode>();
        for (var pages = 0; pages < 200; pages++)
        {
            var path = $"/v1/sync/changes?limit={limit}{extra}" + (since.Length > 0 ? "&since=" + Uri.EscapeDataString(since) : "");
            var page = (await Api.Get(path, session)).Expect(200);
            all.AddRange(page["changes"]!.AsArray().Select(c => c!.DeepClone()));
            since = page.S("cursor");
            if (!(bool)page["more"]!)
                return (all, since);
        }
        throw new InvalidOperationException("more after 200 pages");
    }

    private static Dictionary<string, string> Of(List<JsonNode> list, string entity) =>
        list.Where(c => c.S("entity") == entity).GroupBy(c => c.S("id")).ToDictionary(g => g.Key, g => g.Last().S("op"));

    private static JsonNode Data(List<JsonNode> list, string id) => list.Last(c => c.S("id") == id)["data"]!;

    [Fact]
    public async Task LookaheadPreservesOrderAcrossPageBoundariesAndReplay()
    {
        var owner = await Api.SignUp("A");
        var (_, start) = await FetchChanges(owner, "", 100);
        await Stocked(owner, "SYNC1", "12");
        const string path = "/v1/service-order-questions";
        for (var i = 0; i < 7; i++)
            await Api.Create(owner, path, new { question = $"Question {i}", answerType = "text" });
        var foreign = await Api.Create(await Api.SignUp("B"), path, new { question = "Other", answerType = "text" });

        static string[] Keys(List<JsonNode> changes) =>
            changes.Select(c => $"{c.S("entity")}/{c.S("id")}/{c.S("op")}").ToArray();

        var (expected, _) = await FetchChanges(owner, start, 100);
        Assert.Equal(7, Of(expected, "service_order_question").Count);
        Assert.NotEmpty(Of(expected, "product"));
        Assert.DoesNotContain(expected, c => c.S("id") == foreign);
        foreach (var limit in new[] { 1, 2, 5, 10 })
        {
            var (actual, cursor) = await FetchChanges(owner, start, limit);
            Assert.Equal(Keys(expected), Keys(actual));
            Assert.Empty((await FetchChanges(owner, cursor, limit)).Changes);
        }
    }

    [Fact]
    public async Task SiblingQuestionWithSameIdCannotReplaceOrHideADeletion()
    {
        const string path = "/v1/service-order-questions";
        var owner = await Api.SignUp("A");
        var (_, cursor) = await FetchChanges(owner, "", 100);
        var id = await Api.Create(owner, path, new { question = "Original", answerType = "text" });
        var tenant = await Api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var sibling = await Api.Scalar<Guid>("""
            insert into company(id, tenant_id, legal_name, trade_name, tax_regime)
            values ($1, $2, 'Sibling', 'Sibling', 'simples_nacional') returning company_uuid
            """, Values.Cnpj(), tenant);
        await Api.Exec("""
            insert into service_order_question(tenant_id, company_uuid, id, question)
            values ($1, $2, $3, 'Sibling')
            """, tenant, sibling, Guid.Parse(id));

        var (added, next) = await FetchChanges(owner, cursor, 1);
        Assert.Equal("Original", Data(added, id).S("question"));
        (await Api.Delete($"{path}/{id}", owner)).Expect(204);
        var (removed, _) = await FetchChanges(owner, next, 1);
        Assert.Equal("delete", Of(removed, "service_order_question")[id]);
    }

    [Fact]
    public async Task QuestionScopeSurvivesIncrementalSyncAndRestore()
    {
        const string path = "/v1/service-order-questions";
        const string entity = "service_order_question";
        var owner = await Api.SignUp("A");
        var other = await Api.SignUp("B");
        var (_, start) = await FetchChanges(owner, "", 100);
        var id = await Api.Create(owner, path, new { question = "Liga?", answerType = "yes_no" });
        await Api.Create(other, path, new { question = "Cor?", answerType = "text" });
        var (added, cursor) = await FetchChanges(owner, start, 1);
        Assert.Equal([id], Of(added, entity).Keys);
        Assert.Equal("Liga?", Data(added, id).S("question"));
        (await Api.Delete($"{path}/{id}", owner)).Expect(204);
        var (deleted, next) = await FetchChanges(owner, cursor, 1);
        Assert.Equal("delete", Of(deleted, entity)[id]);
        (await Api.Post($"{path}/{id}/restore", new RawJson("null"), owner)).Expect(200);
        var (restored, _) = await FetchChanges(owner, next, 1);
        Assert.Equal("upsert", Of(restored, entity)[id]);
    }

    [Fact]
    public async Task StoreAndWarehouseSurviveSingleItemSyncPages()
    {
        var owner = await Api.SignUp("Loja");
        var id = await Api.Create(owner, "/v1/stores", new { name = "Filial" });
        var warehouse = (await Api.Get("/v1/warehouses?storeId=" + id, owner)).Expect(200)[0].S("id");
        var (_, cursor) = await FetchChanges(owner, "", 100);
        (await Api.Delete("/v1/stores/" + id, owner)).Expect(204);
        var (removed, next) = await FetchChanges(owner, cursor, 1);
        Assert.Equal("delete", Of(removed, "warehouse")[warehouse]);
        Assert.Equal("delete", Of(removed, "store")[id]);
        (await Api.Post($"/v1/stores/{id}/restore", new RawJson("null"), owner)).Expect(200);
        var (recovered, _) = await FetchChanges(owner, next, 1);
        Assert.Equal("upsert", Of(recovered, "warehouse")[warehouse]);
        Assert.Equal("upsert", Of(recovered, "store")[id]);
    }

    [Theory]
    [InlineData("desktop")]
    [InlineData("mobile")]
    public async Task RestoredHistoryRequiresANewLoadWithoutBreakingLegacyCursors(string profile)
    {
        var owner = await Api.SignUp("Recovery");
        await Stocked(owner, "RESTORE", "10");
        var path = "/v1/sync/changes?profile=" + profile;
        var page = (await Api.Get(path, owner)).Expect(200);
        var cursor = SyncCursor.Decode(page.S("cursor"), page.S("scope"));
        Assert.NotNull(cursor.Checkpoint);
        var current = path + "&since=" + cursor.Encode();
        (await Api.Get(current, owner)).Expect(200);
        cursor.Checkpoint = null;
        var legacy = path + "&since=" + cursor.Encode();
        (await Api.Get(legacy, owner)).Expect(200);
        cursor.Checkpoint = Guid.CreateVersion7();
        (await Api.Get(path + "&since=" + cursor.Encode(), owner)).Problem(410, "sync_reset");
        cursor.Checkpoint = null;
        cursor.Deletes = long.MaxValue;
        (await Api.Get(path + "&since=" + cursor.Encode(), owner)).Problem(410, "sync_reset");
        cursor.Deletes = 0;
        cursor.Entities["product"] = new(DateTime.UtcNow.AddDays(1), Guid.CreateVersion7());
        (await Api.Get(path + "&since=" + cursor.Encode(), owner)).Problem(410, "sync_reset");
        (await Api.Get(path + "&since=!", owner)).Problem(422, "validation_error");

        await using var restored = await fixture.Start("SYNC_GENERATION", Guid.NewGuid().ToString());
        (await restored.Get(current, owner)).Problem(410, "sync_reset");
        (await restored.Get(legacy, owner)).Problem(410, "sync_reset");
        var fresh = (await restored.Get(path, owner)).Expect(200);
        Assert.NotEqual(page.S("scope"), fresh.S("scope"));
        Assert.Contains(fresh["changes"]!.AsArray(), change => change!.S("entity") == "stock_balance");
        var next = (await restored.Get(path + "&since=" + fresh.S("cursor"), owner)).Expect(200);
        Assert.Empty(next["changes"]!.AsArray());
    }

    [Fact]
    public async Task TheSyncLoadsEverythingThenWhatChanged()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "19.90");
        var brand = await Api.Create(o, "/v1/brands", new { name = "Marca X", models = new[] { new { name = "First" }, new { name = "Next" } } });
        var (first, cursor) = await FetchChanges(o, "", 3);
        var (all, _) = await FetchChanges(o, "", 1000);
        Assert.Equal(all.Count, first.Count);
        Assert.Equal(all.Select(c => c.S("id")).Order(), first.Select(c => c.S("id")).Order());
        Assert.Equal("upsert", Of(all, "store")[await Store(o)]);
        Assert.Equal("upsert", Of(all, "product")[a]);
        Assert.Equal("upsert", Of(all, "brand")[brand]);
        Assert.Equal(["FIRST", "NEXT"], Data(first, brand)["models"].All("name"));
        Assert.Equal(Data(all, brand).ToJsonString(), Data(first, brand).ToJsonString());
        Assert.NotEmpty(Of(all, "payment_method"));
        Assert.NotEmpty(Of(all, "unit"));
        Assert.Single(Of(all, "warehouse"));
        Assert.Equal((await Api.Get($"/v1/products/{a}", o)).Expect(200).ToJsonString(), Data(all, a).ToJsonString());
        var balance = Assert.Single(Of(all, "stock_balance")).Key;
        Assert.Equal(a, Data(all, balance).S("productId"));
        Assert.Equal("10.0000", Data(all, balance).S("available"));
        Assert.Equal("4.0000", Data(all, balance).S("averageCost"));
        (var none, cursor) = await FetchChanges(o, cursor, 100);
        Assert.Empty(none);
        (await Api.Put($"/v1/products/{a}", new
        {
            sku = "A", name = "Produto A novo", unitId = (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id"), salePrice = "21.00",
        }, o)).Expect(204);
        (await Api.Delete($"/v1/brands/{brand}", o)).Expect(204);
        var sale = await Api.Create(o, "/v1/sales-orders", await Sale(o, a, "1"));
        (var next, cursor) = await FetchChanges(o, cursor, 100);
        Assert.Equal("upsert", Of(next, "product")[a]);
        Assert.Equal("Produto A novo", Data(next, a).S("name"));
        Assert.Equal("delete", Of(next, "brand")[brand]);
        Assert.Equal("upsert", Of(next, "sales_order")[sale]);
        Assert.Equal(3, next.Count);
        Assert.Null(next[^1]["data"]);
        (await Api.Put($"/v1/sales-orders/{sale}", await Sale(o, a, "3"), o)).Expect(204);
        (var items, cursor) = await FetchChanges(o, cursor, 100);
        Assert.Equal("upsert", Of(items, "sales_order")[sale]);
        Assert.Equal("3.0000", Data(items, sale).S("items.0.quantity"));
        var gone = await Api.Create(o, "/v1/products", new
        {
            sku = "G", name = "Volta", unitId = (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id"), salePrice = "1",
        });
        (_, cursor) = await FetchChanges(o, cursor, 100);
        (await Api.Delete($"/v1/products/{gone}", o)).Expect(204);
        (await Api.Post($"/v1/products/{gone}/restore", new RawJson("null"), o)).Expect(200);
        var (back, _) = await FetchChanges(o, cursor, 100);
        Assert.Equal("upsert", Of(back, "product")[gone]);
    }

    [Fact]
    public async Task TheSyncShowsOnlyWhatTheUserSees()
    {
        var o = await Api.SignUp("Loja A");
        var other = await Api.SignUp("Loja B");
        var seller = await Api.Member(o, "seller");
        var a = await Stocked(o, "A", "10");
        var hidden = await Stocked(other, "B", "10");
        var mine = await Api.Create(seller, "/v1/sales-orders", await Sale(seller, a, "1"));
        var owners = await Api.Create(o, "/v1/sales-orders", await Sale(o, a, "1"));
        var supplier = await Api.Create(o, "/v1/partners", new { personType = "company", name = "Fornecedor", isSupplier = true, isCustomer = false });
        var customer = await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Cliente", isCustomer = true });
        var (list, sellerCursor) = await FetchChanges(seller, "", 1000);
        var sales = Of(list, "sales_order");
        Assert.Equal("upsert", sales[mine]);
        Assert.DoesNotContain(owners, sales.Keys);
        Assert.DoesNotContain(hidden, Of(list, "product").Keys);
        Assert.Equal("upsert", Of(list, "partner")[customer]);
        Assert.DoesNotContain(supplier, Of(list, "partner").Keys);
        Assert.Null(Data(list, a)["costPrice"]);
        var scope = (await Api.Get("/v1/sync/changes?limit=1", o)).Expect(200).S("scope");
        Assert.NotEqual(scope, (await Api.Get("/v1/sync/changes?limit=1", seller)).Expect(200).S("scope"));
        (await Api.Get("/v1/sync/changes?since=" + Uri.EscapeDataString(sellerCursor), o)).Problem(410, "sync_reset");
        (await Api.Get("/v1/sync/changes?since=nada", o)).Invalid("since");
        (await Api.Get("/v1/sync/changes?limit=1001", o)).Invalid("limit");
        (await Api.Get("/v1/sync/changes")).Problem(401, "unauthorized");
    }

    [Fact]
    public async Task AnOfflineSaleIsKeptOnceAndMayTakeMoreThanTheStock()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "10");
        await OpenCash(o, "0");
        var cash = await Cash(o);
        var id = Values.UuidV7();
        var yesterday = DateTime.UtcNow.AddHours(-26);
        var body = await Sale(o, a, "12");
        (body["id"], body["channel"], body["complete"]) = (id, "desktop", true);
        body["offlineAt"] = yesterday.ToString("yyyy-MM-ddTHH:mm:ssZ");
        body["payments"] = Paid(cash, "120.00");
        var online = await Sale(o, a, "12");
        (online["complete"], online["payments"]) = (true, Paid(cash, "120.00"));
        (await Api.Post("/v1/sales-orders", online, o)).Problem(409, "insufficient_stock");
        var sale = (await Api.Post("/v1/sales-orders", body, o)).Expect(201);
        Assert.Equal(id, sale.S("id"));
        Assert.Equal("completed", sale.S("status"));
        Assert.Equal("desktop", sale.S("channel"));
        Assert.True((bool)sale["stockReview"]!);
        Assert.Equal(DateOnly.FromDateTime(yesterday.AddHours(-3)).ToString("yyyy-MM-dd"), sale.S("issueDate"));
        Assert.Equal("-2.0000", await Available(o, a));
        var again = (await Api.Post("/v1/sales-orders", body, o)).Expect(200);
        Assert.Equal(sale.S("code"), again.S("code"));
        Assert.Equal("-2.0000", await Available(o, a));
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from sales_order where tenant_id = public.core_tenant($1)", o.CompanyId));
        Assert.Equal([id], (await Api.Get("/v1/sales-orders?stockReview=true", o)).Expect(200).All("id"));
        Assert.Equal("1", (await Api.Get("/v1/dashboard/summary", o)).Expect(200).S("salesToReview"));
        var reviewed = (await Api.Post($"/v1/sales-orders/{id}/review", null, o)).Expect(200);
        Assert.False((bool)reviewed["stockReview"]!);
        Assert.Equal("completed", reviewed.S("status"));
        Assert.Equal("0", (await Api.Get("/v1/dashboard/summary", o)).Expect(200).S("salesToReview"));
        Assert.Empty((await Api.Get("/v1/sales-orders?stockReview=true", o)).Expect(200).AsArray());
        (await Api.Post($"/v1/sales-orders/{id}/review", null, o)).Expect(200);
        var b = await Sale(o, await Stocked(o, "B", "5"), "1");
        (b["id"], b["complete"]) = (Values.UuidV7(), true);
        b["offlineAt"] = Now(TimeSpan.FromHours(48));
        b["payments"] = Paid(cash, "5.00");
        var ahead = (await Api.Post("/v1/sales-orders", b, o)).Expect(201);
        Assert.False((bool)ahead["stockReview"]!);
        Assert.True(DateTime.Parse(ahead.S("offlineAt")).ToUniversalTime() <= DateTime.UtcNow);
        var draft = await Api.Create(o, "/v1/sales-orders", await Sale(o, a, "1"));
        var put = await Sale(o, a, "1");
        put["offlineAt"] = yesterday.ToString("yyyy-MM-ddTHH:mm:ssZ");
        (await Api.Put($"/v1/sales-orders/{draft}", put, o)).Expect(204);
        Assert.Null((await Api.Get($"/v1/sales-orders/{draft}", o)).Expect(200)["offlineAt"]);
    }

    [Fact]
    public async Task AnOfflineServiceOrderAndCustomerAreKeptOnce()
    {
        var o = await Api.SignUp("Loja A");
        var customer = Values.UuidV7();
        var partner = new JsonObject
        {
            ["id"] = customer, ["personType"] = "individual", ["name"] = "Cliente do balcão", ["document"] = null,
            ["mobile"] = "(11) 98888-7777", ["isCustomer"] = true,
        };
        Assert.Equal(customer, (await Api.Post("/v1/partners", partner, o)).Expect(201).S("id"));
        Assert.Equal("Cliente do balcão", (await Api.Post("/v1/partners", partner, o)).Expect(200).S("name"));
        var order = Values.UuidV7();
        var opened = DateTime.UtcNow.AddHours(-3);
        opened = new DateTime(opened.Ticks - opened.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        var body = new JsonObject
        {
            ["id"] = order, ["storeId"] = await Store(o), ["customerId"] = customer, ["reportedIssue"] = "Não liga", ["priority"] = "urgent",
            ["contactPhone"] = "(11) 98888-7777", ["promisedAt"] = Now(TimeSpan.FromHours(72)),
            ["equipments"] = new JsonArray(new JsonObject
            {
                ["equipmentType"] = "Celular", ["brand"] = "Motorola", ["model"] = "G8", ["serialNumber"] = null, ["imei"] = "359876543210987",
                ["accessories"] = "Capa", ["condition"] = null,
            }),
            ["offlineAt"] = opened.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        };
        var first = (await Api.Post("/v1/service-orders", body, o)).Expect(201);
        Assert.Equal(opened, DateTime.Parse(first.S("openedAt")).ToUniversalTime());
        Assert.Equal("urgent", first.S("priority"));
        Assert.Single(first["equipments"]!.AsArray());
        Assert.Equal(first.S("code"), (await Api.Post("/v1/service-orders", body, o)).Expect(200).S("code"));
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from service_order where tenant_id = public.core_tenant($1)", o.CompanyId));
        var seller = await Api.Member(o, "seller");
        var theirs = await Sale(o, await Stocked(o, "A", "10"), "1");
        theirs["id"] = Values.UuidV7();
        (await Api.Post("/v1/sales-orders", theirs, o)).Expect(201);
        (await Api.Post("/v1/sales-orders", theirs.DeepClone(), seller)).Problem(404, "not_found");
    }

    [Fact]
    public async Task ADeviceRegistersOnceAndCanBeRevoked()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var other = await Api.SignUp("Loja B");
        var phone = Values.UuidV7();
        var first = (await Api.Put($"/v1/sync/devices/{phone}", Device("android", 0), seller)).Expect(201);
        Assert.Equal("1", first.S("number"));
        Assert.Equal(seller.Auth.S("user.id"), first.S("userId"));
        Assert.False((bool)first["hasPushToken"]!);
        var again = (await Api.Put($"/v1/sync/devices/{phone}", Device("android", 3, "ExponentPushToken[abc]"), seller)).Expect(200);
        Assert.Equal("1", again.S("number"));
        Assert.Equal("3", again.S("pending"));
        Assert.True((bool)again["hasPushToken"]!);
        Assert.True((bool)(await Api.Put($"/v1/sync/devices/{phone}", Device("android", 3), seller)).Expect(200)["hasPushToken"]!);
        Assert.False((bool)(await Api.Put($"/v1/sync/devices/{phone}", Device("android", 3, ""), seller)).Expect(200)["hasPushToken"]!);
        var tablet = Values.UuidV7();
        Assert.Equal("2", (await Api.Put($"/v1/sync/devices/{tablet}", Device("ios", 0), o)).Expect(201).S("number"));
        Assert.Equal("1", (await Api.Put($"/v1/sync/devices/{phone}", Device("ios", 0), other)).Expect(201).S("number"));
        (await Api.Put($"/v1/sync/devices/{phone}", Device("android", 0), o)).Problem(409, "device_conflict");
        (await Api.Put($"/v1/sync/devices/{phone}", Device("blackberry", 0), seller)).Invalid("platform");
        (await Api.Put($"/v1/sync/devices/{phone}", new { platform = "android", pending = -1 }, seller)).Invalid("pending");
        (await Api.Put($"/v1/sync/devices/{phone}", Device("android", 0))).Problem(401, "unauthorized");
        Assert.Equal([phone], (await Api.Get("/v1/sync/devices", seller)).Expect(200).All("id"));
        (await Api.Get($"/v1/sync/devices?userId={o.Auth.S("user.id")}", seller)).Problem(403, "forbidden");
        Assert.Equal([phone], (await Api.Get($"/v1/sync/devices?userId={seller.Auth.S("user.id")}", o)).Expect(200).All("id"));
        Assert.Equal("1", (await Api.Get($"/v1/sync/devices/{phone}", o)).Expect(200).S("number"));
        (await Api.Get($"/v1/sync/devices/{tablet}", seller)).Problem(404, "not_found");
        (await Api.Get($"/v1/sync/changes?limit=1&deviceId={phone}", seller)).Expect(200);
        (await Api.Get($"/v1/sync/changes?limit=1&deviceId={phone}", o)).Problem(409, "device_conflict");
        (await Api.Get("/v1/sync/changes?limit=1&deviceId=nada", seller)).Invalid("deviceId");
        (await Api.Delete($"/v1/sync/devices/{tablet}", seller)).Problem(404, "not_found");
        (await Api.Delete($"/v1/sync/devices/{phone}", o)).Expect(204);
        (await Api.Delete($"/v1/sync/devices/{phone}", seller)).Expect(204);
        (await Api.Put($"/v1/sync/devices/{phone}", Device("android", 0), seller)).Problem(401, "device_revoked");
        (await Api.Get($"/v1/sync/changes?limit=1&deviceId={phone}", seller)).Problem(401, "device_revoked");
        (await Api.Get($"/v1/sync/events?deviceId={phone}", seller)).Problem(401, "device_revoked");
        Assert.NotNull((await Api.Get("/v1/sync/devices", seller)).Expect(200)[0]!["revokedAt"]);
        (await Api.Get("/v1/sync/changes?limit=1", seller)).Expect(200);
        (await Api.Delete($"/v1/sync/devices/{tablet}", o)).Expect(204);
        (await Api.Delete($"/v1/sync/devices/{Values.UuidV7()}", o)).Problem(404, "not_found");
    }

    [Fact]
    public async Task TheMobileProfileKeepsLess()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var a = await Stocked(o, "A", "10");
        var mine = await Api.Create(o, "/v1/sales-orders", await Sale(o, a, "1"));
        var old = await Api.Create(o, "/v1/sales-orders", await Sale(o, a, "1"));
        await Api.Exec("update sales_order set issue_date = current_date - 40 where tenant_id = public.core_tenant($1) and id = $2", o.CompanyId, Guid.Parse(old));
        var theirs = await Api.Create(seller, "/v1/sales-orders", await Sale(seller, a, "1"));
        var customer = await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Cliente", isCustomer = true });
        async Task<string> Order(Session session) => await Api.Create(session, "/v1/service-orders", new
        {
            storeId = await Store(session), customerId = customer, reportedIssue = "Não liga", equipments = new[] { new { equipmentType = "Celular" } },
        });
        var (ownOrder, theirOrder) = (await Order(o), await Order(seller));
        var closed = await OpenCash(o, "0");
        (await Api.Post($"/v1/cash-sessions/{closed}/close", new { closingAmountDeclared = "0" }, o)).Expect(200);
        var open = await OpenCash(o, "0");
        var (desktop, desktopCursor) = await FetchChanges(o, "", 1000);
        Assert.All([mine, old, theirs], id => Assert.Equal("upsert", Of(desktop, "sales_order")[id]));
        Assert.Equal(2, Of(desktop, "service_order").Count);
        Assert.Equal(2, Of(desktop, "cash_session").Count);
        var (list, _) = await FetchChanges(o, "", 1000, "&profile=mobile");
        Assert.Equal([mine], Of(list, "sales_order").Keys);
        Assert.Equal([ownOrder], Of(list, "service_order").Keys);
        Assert.DoesNotContain(theirOrder, Of(list, "service_order").Keys);
        Assert.Equal([open], Of(list, "cash_session").Keys);
        var mobile = (await Api.Get("/v1/sync/changes?limit=1&profile=mobile", o)).Expect(200).S("scope");
        var scope = (await Api.Get("/v1/sync/changes?limit=1", o)).Expect(200).S("scope");
        Assert.NotEqual(scope, mobile);
        (await Api.Get("/v1/sync/changes?profile=mobile&since=" + Uri.EscapeDataString(desktopCursor), o)).Problem(410, "sync_reset");
        (await Api.Get("/v1/sync/changes?profile=celular", o)).Invalid("profile");
        Assert.Equal(scope, (await Api.Get("/v1/sync/changes?limit=1&profile=desktop", o)).Expect(200).S("scope"));
    }

    [Fact]
    public async Task AnOfflineSaleJoinsTheSessionOpenWhenItWasMade()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "50");
        var account = await CashAccount(o);
        var cash = await Cash(o);
        async Task<string> Balance() => (await Api.Get($"/v1/financial-accounts/{account}", o)).Expect(200).S("currentBalance");
        var session = await OpenCash(o, "0");
        await Api.Exec("update cash_session set opened_at = now() - interval '2 hours' where tenant_id = public.core_tenant($1) and id = $2", o.CompanyId, Guid.Parse(session));
        async Task<JsonObject> Offline(TimeSpan ago, string amount)
        {
            var body = await Sale(o, a, "1");
            (body["id"], body["channel"], body["complete"]) = (Values.UuidV7(), "mobile", true);
            body["offlineAt"] = Now(-ago);
            body["payments"] = Paid(cash, amount);
            return body;
        }
        var phone = Values.UuidV7();
        (await Api.Put($"/v1/sync/devices/{phone}", Device("android", 1), o)).Expect(201);
        var summary = (await Api.Get($"/v1/cash-sessions/{session}/summary", o)).Expect(200);
        Assert.Equal(phone, summary.S("pendingDevices.0.id"));
        Assert.Equal("1", summary.S("pendingDevices.0.pending"));
        var closed = (await Api.Post($"/v1/cash-sessions/{session}/close", new { closingAmountDeclared = "50.00" }, o)).Expect(200);
        Assert.Equal("50.00", closed.S("difference"));
        Assert.Equal("50.00", await Balance());
        var made = await Offline(TimeSpan.FromHours(1), "50.00");
        var sale = (await Api.Post("/v1/sales-orders", made, o)).Expect(201);
        Assert.Equal(session, sale.S("cashSessionId"));
        Assert.True((bool)sale["lateEntry"]!);
        Assert.Equal("completed", sale.S("status"));
        var late = (await Api.Get($"/v1/cash-sessions/{session}", o)).Expect(200);
        Assert.Equal("closed", late.S("status"));
        Assert.Equal("50.00", late.S("closingAmountExpected"));
        Assert.Equal("0.00", late.S("difference"));
        Assert.Equal("50.00", late.S("lateCash"));
        Assert.Equal("50.00", await Balance());
        Assert.Equal("50.00", (await Api.Get($"/v1/cash-sessions/{session}/summary", o)).Expect(200).S("expected"));
        (await Api.Post("/v1/sales-orders", made.DeepClone(), o)).Expect(200);
        Assert.Equal("50.00", (await Api.Get($"/v1/cash-sessions/{session}", o)).Expect(200).S("lateCash"));
        var now = await OpenCash(o, "0");
        await Api.Exec("update cash_session set opened_at = now() - interval '30 minutes' where tenant_id = public.core_tenant($1) and id = $2", o.CompanyId, Guid.Parse(now));
        var before = (await Api.Post("/v1/sales-orders", await Offline(TimeSpan.FromHours(5), "50.00"), o)).Expect(201);
        Assert.Equal(now, before.S("cashSessionId"));
        Assert.False((bool)before["lateEntry"]!);
        var inOpen = (await Api.Post("/v1/sales-orders", await Offline(TimeSpan.Zero, "50.00"), o)).Expect(201);
        Assert.Equal(now, inOpen.S("cashSessionId"));
        Assert.False((bool)inOpen["lateEntry"]!);
        (await Api.Post($"/v1/cash-sessions/{now}/close", new { closingAmountDeclared = "100.00" }, o)).Expect(200);
        (await Api.Post("/v1/sales-orders", await Offline(TimeSpan.FromHours(5), "50.00"), o)).Problem(409, "cash_session_required");
    }

    [Fact]
    public async Task TheOfflineNeedsItsPermission()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "10");
        (await Api.Post("/v1/roles", new
        {
            code = "balcao_online", name = "Balcão online", permissionCodes = new[]
            {
                "stores.read", "products.read", "partners.read", "partners.create", "payment_methods.read", "sales.read", "sales.create",
                "sales.complete", "cash_sessions.open", "service_orders.read", "service_orders.create", "units.read", "warehouses.read",
            },
        }, o)).Expect(201);
        var clerk = await Api.Member(o, "balcao_online");
        await OpenCash(clerk, "0");
        var body = await Sale(clerk, a, "1");
        (body["id"], body["complete"]) = (Values.UuidV7(), true);
        body["payments"] = Paid(await Cash(o), "10.00");
        body["offlineAt"] = Now(TimeSpan.Zero);
        (await Api.Post("/v1/sales-orders", body.DeepClone(), clerk)).Problem(403, "forbidden");
        body.Remove("offlineAt");
        (await Api.Post("/v1/sales-orders", body, clerk)).Expect(201);
        var customer = await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Cliente", isCustomer = true });
        var order = new JsonObject
        {
            ["storeId"] = await Store(clerk), ["customerId"] = customer, ["reportedIssue"] = "Não liga",
            ["equipments"] = new JsonArray(new JsonObject { ["equipmentType"] = "Celular" }), ["offlineAt"] = Now(TimeSpan.Zero),
        };
        (await Api.Post("/v1/service-orders", order.DeepClone(), clerk)).Problem(403, "forbidden");
        var seller = await Api.Member(o, "seller");
        (await Api.Post("/v1/service-orders", order, seller)).Expect(201);
    }

    private sealed class EventStream(HttpResponseMessage response, CancellationTokenSource cancel) : IAsyncDisposable
    {
        public Channel<List<string>> Changed { get; } = Channel.CreateUnbounded<List<string>>();
        public Channel<bool> Pings { get; } = Channel.CreateUnbounded<bool>();
        public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Ended { get; private set; } = Task.CompletedTask;

        public void Read() => Ended = Task.Run(async () =>
        {
            try
            {
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancel.Token));
                var kind = "";
                while (await reader.ReadLineAsync(cancel.Token) is { } line)
                {
                    if (line == ": ok") Opened.TrySetResult();
                    else if (line == ": ping") Pings.Writer.TryWrite(true);
                    else if (line.StartsWith("event: ", StringComparison.Ordinal)) kind = line[7..];
                    else if (line.StartsWith("data: ", StringComparison.Ordinal) && kind == "change")
                        Changed.Writer.TryWrite(JsonNode.Parse(line[6..])!["entities"]!.AsArray().Select(e => (string)e!).ToList());
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
            }
        });

        public async Task<List<string>> Next()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return await Changed.Reader.ReadAsync(timeout.Token);
        }

        public async Task<List<string>> Until(string entity)
        {
            while (true)
            {
                var entities = await Next();
                if (entities.Contains(entity)) return entities;
            }
        }

        public async Task Quiet(TimeSpan wait)
        {
            await Task.Delay(wait);
            Assert.False(Changed.Reader.TryRead(out var entities), "a change: " + string.Join(",", entities ?? []));
        }

        private bool _disposed;

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await cancel.CancelAsync();
            await Ended;
            response.Dispose();
            cancel.Dispose();
        }
    }

    private async Task<EventStream> OpenStream(Session session)
    {
        await Api.Services.GetRequiredService<Changes>().Listening.WaitAsync(TimeSpan.FromSeconds(10));
        var cancel = new CancellationTokenSource();
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/sync/events");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        var response = await Api.NewClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.ToString());
        Assert.Empty(response.Content.Headers.ContentEncoding);
        var stream = new EventStream(response, cancel);
        stream.Read();
        await stream.Opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
        return stream;
    }

    [Fact]
    public async Task TheEventsTellWhatChanged()
    {
        var o = await Api.SignUp("Loja A");
        var other = await Api.SignUp("Loja B");
        var changes = Api.Services.GetRequiredService<Changes>();
        await using var events = await OpenStream(o);
        var open = changes.Open();
        Assert.True(open >= 1);
        await Api.Create(o, "/v1/brands", new { name = "Marca X" });
        Assert.Equal(["brand"], await events.Next());
        await Api.Create(other, "/v1/brands", new { name = "Marca Y" });
        await events.Quiet(TimeSpan.FromMilliseconds(300));
        var a = await Stocked(o, "A", "10");
        await events.Until("stock_balance");
        await OpenCash(o, "0");
        await events.Until("cash_session");
        var body = await Sale(o, a, "1");
        (body["complete"], body["payments"]) = (true, Paid(await Cash(o), "10.00"));
        (await Api.Post("/v1/sales-orders", body, o)).Expect(201);
        Assert.Contains("stock_balance", await events.Until("sales_order"));
        await Api.Create(o, "/v1/colors", new { name = "Azul" });
        await events.Quiet(TimeSpan.FromMilliseconds(300));
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            await events.Pings.Reader.ReadAsync(timeout.Token);
        await events.DisposeAsync();
        for (var i = 0; i < 50 && changes.Open() >= open; i++)
            await Task.Delay(50);
        Assert.Equal(open - 1, changes.Open());
    }

    [Fact]
    public async Task TheEventsNeedASignedInUser()
    {
        (await Api.Get("/v1/sync/events")).Problem(401, "unauthorized");
        (await Api.Get("/v1/sync/events", new Session("nada", "", "", "", new JsonObject()))).Problem(401, "token_invalid");
    }

    private sealed class FakeExpo : HttpMessageHandler
    {
        public List<string> Auth { get; } = [];
        private readonly List<string> _to = [];
        public Channel<bool> Got { get; } = Channel.CreateUnbounded<bool>();

        public List<string> To()
        {
            lock (_to)
            {
                var sent = _to.Order().ToList();
                _to.Clear();
                return sent;
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var batch = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsArray();
            var tickets = new JsonArray();
            lock (_to)
            {
                Auth.Add(request.Headers.Authorization?.ToString() ?? "");
                foreach (var message in batch)
                {
                    Assert.True((bool)message!["_contentAvailable"]!);
                    Assert.True((bool)message["data"]!["sync"]!);
                    var token = (string)message["to"]!;
                    _to.Add(token);
                    tickets.Add(token == "ExponentPushToken[gone]"
                        ? new JsonObject { ["status"] = "error", ["details"] = new JsonObject { ["error"] = "DeviceNotRegistered" } }
                        : new JsonObject { ["status"] = "ok", ["id"] = "x" });
                }
            }
            Got.Writer.TryWrite(true);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(new JsonObject { ["data"] = tickets }.ToJsonString(), Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task ThePhonesGetASilentPushWhenTheCompanyChanges()
    {
        var fake = new FakeExpo();
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var phone = Values.UuidV7();
        (await Api.Put($"/v1/sync/devices/{phone}", Device("android", 0, "ExponentPushToken[phone]"), seller)).Expect(201);
        var gone = Values.UuidV7();
        (await Api.Put($"/v1/sync/devices/{gone}", Device("ios", 0, "ExponentPushToken[gone]"), o)).Expect(201);
        var revoked = Values.UuidV7();
        (await Api.Put($"/v1/sync/devices/{revoked}", Device("ios", 0, "ExponentPushToken[revoked]"), o)).Expect(201);
        (await Api.Delete($"/v1/sync/devices/{revoked}", o)).Expect(204);
        (await Api.Put($"/v1/sync/devices/{Values.UuidV7()}", Device("android", 0), o)).Expect(201);
        var changes = Api.Services.GetRequiredService<Changes>();
        using var http = new HttpClient(fake);
        var pusher = new Pusher(Api.Services.GetRequiredService<DbSession>(), changes, http, "https://expo.test/push", "segredo", NullLogger.Instance);
        var every = Pusher.PushEvery;
        try
        {
            Assert.Equal(2, await pusher.Push(o.CompanyId));
            Assert.Equal(["ExponentPushToken[gone]", "ExponentPushToken[phone]"], fake.To());
            Assert.Equal("Bearer segredo", fake.Auth[0]);
            Assert.False((bool)(await Api.Get($"/v1/sync/devices/{gone}", o)).Expect(200)["hasPushToken"]!);
            Assert.Equal(0, await pusher.Push(o.CompanyId));
            Pusher.PushEvery = TimeSpan.Zero;
            Assert.Equal(1, await pusher.Push(o.CompanyId));
            Assert.Equal(["ExponentPushToken[phone]"], fake.To());
            await changes.Listening.WaitAsync(TimeSpan.FromSeconds(10));
            using var stop = new CancellationTokenSource();
            var running = pusher.Run(stop.Token);
            while (fake.Got.Reader.TryRead(out _)) { }
            await Api.Create(o, "/v1/brands", new { name = "Marca nova" });
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                await fake.Got.Reader.ReadAsync(timeout.Token);
            Assert.Equal(["ExponentPushToken[phone]"], fake.To());
            await stop.CancelAsync();
            await running;
        }
        finally
        {
            Pusher.PushEvery = every;
        }
    }

    [Fact]
    public async Task AMemberOfSomeStoresSeesAndWritesOnlyThose()
    {
        var o = await Api.SignUp("Loja Multi Filial");
        var storeA = await Store(o);
        var storeB = await Api.Create(o, "/v1/stores", new { code = "F2", name = "Filial 2" });
        var product = await Stocked(o, "STR1", "25.00");
        object In(string store) => new { storeId = store, items = new[] { new { productId = product, quantity = "1" } } };
        var orderInB = await Api.Create(o, "/v1/sales-orders", In(storeB));
        var manager = await Api.Member(o, "manager");
        (await Api.Put($"/v1/users/{await Api.MemberId(o, manager.Email)}",
            new { roleIds = new[] { await Api.RoleId(o, "manager") }, storeIds = new[] { storeA }, status = "active" }, o)).Expect(200);
        Assert.Empty((await Api.Get("/v1/sales-orders", manager)).Expect(200).AsArray());
        Assert.Equal("0", (await Api.Get("/v1/sales-orders/count", manager)).Expect(200).ToJsonString());
        (await Api.Get($"/v1/sales-orders/{orderInB}", manager)).Expect(404);
        (await Api.Put($"/v1/sales-orders/{orderInB}", In(storeB), manager)).Expect(404);
        (await Api.Post("/v1/sales-orders", In(storeB), manager)).Problem(403, "store_forbidden");
        (await Api.Post("/v1/cash-sessions/open", new { storeId = storeB, financialAccountId = await CashAccount(o), openingAmount = "0" }, manager))
            .Problem(403, "store_forbidden");
        (await Api.Get($"/v1/cash-sessions/current?storeId={storeB}", manager)).Problem(403, "store_forbidden");
        (await Api.Get($"/v1/dashboard/summary?storeId={storeB}", manager)).Problem(403, "store_forbidden");
        (await Api.Get($"/v1/dashboard/summary?storeId={storeA}", manager)).Expect(200);
        var orderInA = await Api.Create(manager, "/v1/sales-orders", In(storeA));
        (await Api.Get($"/v1/sales-orders/{orderInA}", manager)).Expect(200);
        Assert.Equal("1", (await Api.Get("/v1/sales-orders/count", manager)).Expect(200).ToJsonString());
        var (list, _) = await FetchChanges(manager, "", 1000);
        Assert.Equal([storeA], Of(list, "store").Keys);
        Assert.Equal([orderInA], Of(list, "sales_order").Keys);
    }

    [Fact]
    public async Task TheSummariesShowWhatTheCallerReads()
    {
        var o = await Api.SignUp("Loja Resumo");
        var storeA = await Store(o);
        var storeB = await Api.Create(o, "/v1/stores", new { code = "F2", name = "Filial 2" });
        var product = await Stocked(o, "SUM1", "100.00");
        var customer = await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Cliente", isCustomer = true });
        await OpenCash(o, "50.00");
        var sale = await Api.Create(o, "/v1/sales-orders",
            new { storeId = storeA, customerId = customer, items = new[] { new { productId = product, quantity = "1" } } });
        (await Api.Post($"/v1/sales-orders/{sale}/complete", new { payments = Paid(await Cash(o), "100.00") }, o)).Expect(200);
        Assert.Equal("1", (await Api.Get($"/v1/partners/{customer}/summary", o)).Expect(200).S("salesCount"));
        Assert.Equal("1", (await Api.Get("/v1/dashboard/summary?period=7d", o)).Expect(200).S("sales.current.count"));
        var role = await Api.Create(o, "/v1/roles",
            new { code = "somente_cadastro", name = "Somente Cadastro", permissionCodes = new[] { "partners.read", "dashboard.read" } });
        var viewer = await Api.Member(o, "seller");
        (await Api.Put($"/v1/users/{await Api.MemberId(o, viewer.Email)}",
            new { roleIds = new[] { role }, storeIds = new[] { storeA }, status = "active" }, o)).Expect(200);
        var partner = (await Api.Get($"/v1/partners/{customer}/summary", viewer)).Expect(200);
        Assert.Equal("0", partner.S("salesCount"));
        Assert.Equal("0.00", partner.S("totalSold"));
        var summary = (await Api.Get("/v1/dashboard/summary?period=7d", viewer)).Expect(200);
        Assert.Equal("0", summary.S("sales.current.count"));
        Assert.Empty(summary["topProducts"]!.AsArray());
        Assert.Equal("0", summary.S("salesToReview"));
        Assert.All((await Api.Get("/v1/dashboard/sales-chart?period=7d", viewer)).Expect(200).AsArray(), d => Assert.Equal("0", d.S("count")));
        (await Api.Get($"/v1/dashboard/summary?storeId={storeB}", viewer)).Problem(403, "store_forbidden");
    }
}
