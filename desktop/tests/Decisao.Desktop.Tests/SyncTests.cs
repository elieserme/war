using System.Text.Json.Nodes;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;
using Decisao.Desktop.Core.Sync;

namespace Decisao.Desktop.Tests;

public class SyncEngineTests : IDisposable
{
    readonly TempDir dir = new();
    readonly FakeApi fake = new();
    readonly LocalDb db;
    readonly ApiClient api;
    readonly SyncEngine engine;

    public SyncEngineTests()
    {
        db = LocalDb.Open(dir.File("sync.db"));
        var tokens = new Tokens();
        tokens.Set("access", "refresh");
        api = new ApiClient("https://api.test/v1", tokens, fake);
        engine = new SyncEngine(db, api);
    }

    public void Dispose()
    {
        db.Dispose();
        api.Dispose();
        dir.Dispose();
    }

    static JsonObject Page(string cursor, bool more, params JsonObject[] changes) =>
        new() { ["cursor"] = cursor, ["more"] = more, ["scope"] = "x", ["changes"] = new JsonArray(changes) };

    static JsonObject Up(string entity, string json) => new() { ["entity"] = entity, ["op"] = "upsert", ["id"] = Json.Parse(json).Str("id"), ["data"] = Json.Parse(json) };

    [Fact]
    public async Task TheFirstLoadComesInPagesAndThenTheChanges()
    {
        var calls = 0;
        fake.On("GET /sync/changes", (request, _) =>
        {
            calls++;
            var since = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["since"];
            return since switch
            {
                null => (200, Page("c1", true, Up("brand", """{"id":"b1","name":"Acme"}"""), Up("store", """{"id":"s1","name":"Centro"}""")).ToJsonString()),
                "c1" => (200, Page("c2", false, Up("product", """{"id":"p1","name":"Café","active":true}"""),
                    Up("future_thing", """{"id":"f1"}""")).ToJsonString()),
                "c2" => (200, Page("c3", false, new JsonObject { ["entity"] = "brand", ["op"] = "delete", ["id"] = "b1" }).ToJsonString()),
                _ => (500, "{}"),
            };
        });
        Assert.Equal(3, await engine.PullAsync());
        Assert.Equal(2, calls);
        Assert.Equal("Café", db.Scalar("SELECT name FROM product"));
        Assert.NotEqual("", engine.SyncedAt());
        Assert.Equal(1, await engine.PullAsync());
        Assert.Equal("0", db.Scalar("SELECT count(*) FROM brand"));
        Assert.Equal("c3", db.Scalar("SELECT cursor FROM sync_state"));
    }

    [Fact]
    public async Task A410LoadsEverythingAgain()
    {
        new MirrorWriter(db).Upsert("brand", Json.Parse("""{"id":"old","name":"Velha"}"""));
        db.Execute("INSERT INTO sync_state (entity, cursor) VALUES ('changes', 'stale')");
        fake.On("GET /sync/changes", (request, _) => request.RequestUri!.Query.Contains("since=stale")
            ? (410, FakeApi.ProblemBody("sync_reset", "O escopo mudou."))
            : (200, Page("n1", false, Up("brand", """{"id":"new","name":"Nova"}""")).ToJsonString()));
        Assert.Equal(1, await engine.PullAsync());
        Assert.Equal("new", db.Scalar("SELECT group_concat(id) FROM brand"));
    }

    [Fact]
    public async Task ResetResumesAndDeductsOnlyTheSaleMissingFromTheServer()
    {
        db.Execute("INSERT INTO sync_state (entity, cursor) VALUES ('changes', 'old')");
        foreach (var id in new[] { "local", "accepted" })
        {
            var sale = Json.Parse("""{"storeId":"s","provisional":true,"items":[{"productId":"p","quantity":"1.2500"}]}""");
            sale["id"] = id;
            new MirrorWriter(db).Upsert("sales_order", sale);
            SyncEngine.Enqueue(db, "sales_order", id, sale);
        }
        var interrupted = false;
        fake.On("GET /sync/changes", (request, _) =>
        {
            var since = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["since"];
            if (since == "stock" && !interrupted)
            {
                interrupted = true;
                return (500, FakeApi.ProblemBody("internal_error", "Falha."));
            }
            return since switch
            {
                "old" => (410, FakeApi.ProblemBody("sync_reset", "Recarregue.")),
                null => (200, Page("stock", true, Up("product", """{"id":"p"}"""),
                    Up("warehouse", """{"id":"w","storeId":"s"}"""),
                    Up("stock_balance", """{"id":"b","warehouseId":"w","productId":"p","quantity":"9.0000","available":"8.0000"}""")).ToJsonString()),
                "stock" => (200, Page("done", false, Up("sales_order", """{"id":"accepted","storeId":"s"}""")).ToJsonString()),
                _ => (200, Page("done", false).ToJsonString())
            };
        });
        await Assert.ThrowsAsync<ApiException>(() => engine.PullAsync());
        Assert.Equal("9.0000", db.Scalar("SELECT quantity FROM stock_balance"));
        var resumed = new SyncEngine(db, api);
        await resumed.PullAsync();
        await resumed.PullAsync();
        Assert.Equal("7.7500", db.Scalar("SELECT quantity FROM stock_balance"));
        Assert.Equal("6.7500", db.Scalar("SELECT available FROM stock_balance"));
        Assert.Equal(2, resumed.Pending());
    }

    [Fact]
    public async Task A410KeepsWhatStillWaitsInTheOutbox()
    {
        var writer = new MirrorWriter(db);
        writer.Upsert("partner", Json.Parse("""{"id":"synced","name":"Da API"}"""));
        writer.Upsert("partner", Json.Parse("""{"id":"waiting","name":"Feito aqui"}"""));
        writer.Upsert("partner", Json.Parse("""{"id":"refused","name":"Recusado"}"""));
        SyncEngine.Enqueue(db, "partner", "waiting", new JsonObject { ["id"] = "waiting", ["name"] = "Feito aqui" });
        SyncEngine.Enqueue(db, "partner", "refused", new JsonObject { ["id"] = "refused", ["name"] = "Recusado" });
        db.Execute("UPDATE outbox SET status = 'conflict' WHERE entity_id = 'refused'");
        db.Execute("INSERT INTO sync_state (entity, cursor) VALUES ('changes', 'stale')");
        fake.On("GET /sync/changes", (request, _) => request.RequestUri!.Query.Contains("since=stale")
            ? (410, FakeApi.ProblemBody("sync_reset", "O escopo mudou."))
            : (200, Page("n1", false).ToJsonString()));
        await engine.PullAsync();
        Assert.Equal("refused,waiting", db.Scalar("SELECT group_concat(id) FROM (SELECT id FROM partner ORDER BY id)"));
    }

    [Fact]
    public async Task WhatWentUpLongAgoLeavesTheOutbox()
    {
        foreach (var id in new[] { "old", "recent", "waiting" })
            SyncEngine.Enqueue(db, "partner", id, new JsonObject { ["id"] = id, ["name"] = id });
        db.Execute("UPDATE outbox SET status = 'sent', sent_at = $at WHERE entity_id = 'old'", "at", SyncEngine.UtcStamp(-200 * 86400));
        db.Execute("UPDATE outbox SET status = 'sent', sent_at = $at WHERE entity_id = 'recent'", "at", SyncEngine.UtcStamp(-86400));
        fake.On("GET /sync/changes", (_, _) => (200, Page("n1", false).ToJsonString()));
        await engine.PullAsync();
        Assert.Equal("recent,waiting", db.Scalar("SELECT group_concat(entity_id) FROM (SELECT entity_id FROM outbox ORDER BY entity_id)"));
    }

    [Theory]
    [InlineData("insufficient_stock", "após a reposição")]
    [InlineData("cash_session_review", "data original")]
    [InlineData("payment_schedule_changed", "não repita a cobrança")]
    public async Task SaleReviewSurvivesRestartAndLostReply(string code, string guidance)
    {
        var path = dir.File("review.db");
        var id = UuidV7.New();
        var original = new JsonObject
        {
            ["id"] = id, ["provisionalCode"] = "D03-000124",
            ["offlineAt"] = "2026-12-01T13:00:00Z", ["channel"] = "desktop"
        };
        var effects = new HashSet<string>();
        var requests = 0;
        fake.On("POST /sales-orders", (_, body) =>
        {
            if (++requests == 1) return (409, FakeApi.ProblemBody(code, "Revisão necessária."));
            effects.Add(Json.Parse(body).Str("id"));
            if (requests == 2) return (503, "{}");
            return (200, new JsonObject { ["id"] = id, ["code"] = "PV-000001", ["status"] = "completed" }.ToJsonString());
        });
        using (var local = LocalDb.Open(path))
        {
            SyncEngine.Enqueue(local, "sales_order", id, original);
            Assert.Equal(0, await new SyncEngine(local, api).PushAsync());
        }
        using (var local = LocalDb.Open(path))
        {
            var queue = new SyncEngine(local, api);
            var pending = Assert.Single(queue.Items());
            Assert.Equal("conflict", pending.Status);
            Assert.Contains(guidance, pending.Error);
            Assert.Contains("Revisão necessária.", pending.Error);
            Assert.Equal(0, await queue.PushAsync());
            Assert.Equal(1, requests);
            queue.Retry(pending.Id);
            Assert.Equal(0, await queue.PushAsync());
        }
        using (var local = LocalDb.Open(path))
        {
            var queue = new SyncEngine(local, api);
            Assert.Equal("pending", Assert.Single(queue.Items()).Status);
            local.Execute("UPDATE outbox SET next_try_at = NULL");
            Assert.Equal(1, await queue.PushAsync());
            Assert.Equal("sent", Assert.Single(queue.Items()).Status);
            Assert.Equal("PV-000001", local.Scalar("SELECT code FROM sales_order WHERE id=$id", "id", id));
        }
        Assert.Equal(id, Assert.Single(effects));
        Assert.Equal(3, requests);
        Assert.All(fake.Posts("/sales-orders"), post => Assert.True(JsonNode.DeepEquals(original, JsonNode.Parse(post.Body))));
    }

    [Theory]
    [InlineData(503, "unavailable")]
    [InlineData(423, "billing_read_only")]
    public async Task TheQueueGoesInOrderWithConflictsAndRetries(int status, string code)
    {
        var bodies = new[] { "first", "second", "third" };
        foreach (var name in bodies)
        {
            SyncEngine.Enqueue(db, "partner", name, new JsonObject { ["id"] = name, ["name"] = name });
            await Task.Delay(2); // a different created_at for each, as on the counter
        }
        fake.On("POST /partners", (_, body) => Json.Parse(body).Str("name") switch
        {
            "first" => (201, """{"id":"first","name":"first","active":true}"""),
            "second" => (422, FakeApi.ProblemBody("validation_error", "Dados inválidos.",
                new JsonObject { ["document"] = new JsonArray("CPF inválido.") })),
            _ => (status, FakeApi.ProblemBody(code, "Envio temporariamente indisponível.")),
        });
        Assert.Equal(1, await engine.PushAsync());
        var items = engine.Items();
        Assert.Equal(["conflict", "pending", "sent"], items.Select(i => i.Status));
        Assert.Contains("CPF inválido.", items[0].Error);
        Assert.Equal(1, engine.Conflicts());
        Assert.Equal(1, engine.Pending());
        Assert.Equal("first", db.Scalar("SELECT name FROM partner"));
        // The third waits its turn: a second push does not try it before the time
        var before = fake.Posts("/partners").Count();
        Assert.Equal(0, await engine.PushAsync());
        Assert.Equal(before, fake.Posts("/partners").Count());
        // The conflict fixed and sent again; the discard of one never sent
        engine.Retry(items[0].Id);
        Assert.Equal(2, engine.Pending());
        engine.Discard(items[1].Id);
        Assert.Equal(1, engine.Pending());
    }

    [Fact]
    public async Task NoNetworkIsOfflineAndA401StopsTheQueue()
    {
        SyncEngine.Enqueue(db, "partner", "a", new JsonObject { ["id"] = "a" });
        fake.Offline = true;
        await Assert.ThrowsAsync<NetworkException>(() => engine.PushAsync());
        Assert.Equal(0, engine.Items()[0].Attempts);
        fake.Offline = false;
        fake.On("POST /partners", 401, FakeApi.ProblemBody("token_expired", "Expirou."));
        fake.On("POST /auth/refresh", 401, FakeApi.ProblemBody("token_invalid", "Sessão encerrada."));
        var ended = false;
        api.SessionEnded += () => ended = true;
        var e = await Assert.ThrowsAsync<ApiException>(() => engine.PushAsync());
        Assert.Equal(401, e.Status);
        Assert.True(ended);
        Assert.Equal("pending", engine.Items()[0].Status);
    }

    [Fact]
    public async Task AnExpiredTokenIsRenewedOnceForAll()
    {
        fake.On("GET /auth/me", (request, _) => request.Headers.Authorization?.Parameter == "access2"
            ? (200, """{"user":{"name":"Ana"}}""")
            : (401, FakeApi.ProblemBody("token_expired", "Expirou.")));
        fake.On("POST /auth/refresh", (_, _) =>
        {
            Thread.Sleep(50);
            return (200, """{"accessToken":"access2","refreshToken":"refresh2"}""");
        });
        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => api.GetAsync("/auth/me")));
        Assert.All(answers, a => Assert.Equal("Ana", a?["user"].Str("name")));
        Assert.Single(fake.Posts("/auth/refresh"));
        Assert.Equal("refresh2", api.Tokens.Refresh);
    }
}

public class SyncServiceTests : IDisposable
{
    readonly TempDir dir = new();
    readonly FakeApi fake = new();
    readonly ApiClient api;

    public SyncServiceTests()
    {
        using (LocalDb.Open(dir.File("svc.db")))
        {
        }
        var tokens = new Tokens();
        tokens.Set("access", "refresh");
        api = new ApiClient("https://api.test/v1", tokens, fake);
    }

    public void Dispose()
    {
        api.Dispose();
        dir.Dispose();
    }

    static async Task Until(Func<bool> condition, int ms = 10000)
    {
        var until = Environment.TickCount64 + ms;
        while (!condition())
        {
            if (Environment.TickCount64 > until)
                throw new TimeoutException("A condição não veio a tempo.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task AnEventPullsNowAndOnceMoreAfterTheSettle()
    {
        var pulls = 0;
        fake.On("GET /sync/changes", (_, _) =>
        {
            Interlocked.Increment(ref pulls);
            return (200, """{"cursor":"c","more":false,"changes":[]}""");
        });
        var events = fake.OpenEvents();
        await using var service = new SyncService(dir.File("svc.db"), api)
        {
            Interval = TimeSpan.FromMinutes(10), Settle = TimeSpan.FromMilliseconds(300),
        };
        var statuses = new List<SyncStatus>();
        service.StatusChanged += s => { lock (statuses) statuses.Add(s); };
        service.Start();
        await Until(() => service.Cycles >= 1);
        await events.Writer.WriteAsync(": ok");
        await events.Writer.WriteAsync("");
        await Until(() => service.Cycles >= 3);
        var before = Volatile.Read(ref pulls);
        await events.Writer.WriteAsync("event: change");
        await events.Writer.WriteAsync("""data: {"entities":["product"]}""");
        await events.Writer.WriteAsync("");
        await Until(() => service.Changes == 1 && Volatile.Read(ref pulls) >= before + 2);
        lock (statuses)
            Assert.All(statuses, s => Assert.True(s.Online));
    }

    [Fact]
    public async Task WithoutNetworkItIsOfflineAndAWakeSendsTheQueue()
    {
        fake.Offline = true;
        await using var service = new SyncService(dir.File("svc.db"), api) { Interval = TimeSpan.FromMinutes(10) };
        service.Start();
        await Until(() => service.Cycles >= 1);
        Assert.False(service.Status.Online);
        fake.Offline = false;
        fake.On("GET /sync/changes", 200, """{"cursor":"c","more":false,"changes":[]}""");
        service.Wake();
        await Until(() => service.Status.Online);
        Assert.NotEqual("", service.Status.SyncedAt);
    }

    [Fact]
    public async Task TheEndOfTheSessionStopsTheSync()
    {
        fake.On("GET /sync/changes", 401, FakeApi.ProblemBody("token_invalid", "Encerrada."));
        fake.On("POST /auth/refresh", 401, FakeApi.ProblemBody("token_invalid", "Encerrada."));
        await using var service = new SyncService(dir.File("svc.db"), api) { Interval = TimeSpan.FromMinutes(10) };
        service.Start();
        await Until(() => service.Status.SessionEnded);
        Assert.Equal("", api.Tokens.Refresh);
    }
}
