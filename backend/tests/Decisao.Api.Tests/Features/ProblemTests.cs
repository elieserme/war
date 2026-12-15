using Decisao.Api.Tests.Infrastructure;

namespace Decisao.Api.Tests.Features;

[Collection("api")]
public sealed class ProblemTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task HealthAnswersUp()
    {
        var health = (await Api.Get("/health")).Expect(200);
        Assert.Equal("UP", (string?)health["status"]);
        // The whole /health also asks the storage; /health/ready the database only
        Assert.Equal("""["Database connections health check","Storage health check"]""",
            new System.Text.Json.Nodes.JsonArray([.. health["checks"]!.AsArray().Select(c => c!["name"]!.DeepClone())]).ToJsonString());
        Assert.Equal("""{"status":"UP","checks":[]}""", (await Api.Get("/health/live")).Expect(200).ToJsonString());
        var ready = (await Api.Get("/health/ready")).Expect(200);
        Assert.Equal("Database connections health check", (string?)ready["checks"]![0]!["name"]);
        Assert.Single(ready["checks"]!.AsArray());
    }

    /// <summary>The metrics count a request by its route pattern, never by its path, and by the class of its status</summary>
    [Fact]
    public async Task TheMetricsCountARequestByItsRoutePattern()
    {
        var metrics = Decisao.Api.Common.Http.Metrics.Process;
        var before = metrics.CountOf("GET", "/v1/colors/{recordId}");
        (await Api.Get("/v1/colors/" + Guid.NewGuid())).Expect(401);
        Assert.Equal(before + 1, metrics.CountOf("GET", "/v1/colors/{recordId}"));
        (await Api.Get("/nada-" + Values.Unique())).Problem(404, "not_found");
        var text = metrics.Text();
        Assert.Contains("http_requests_total{method=\"GET\",route=\"/v1/colors/{recordId}\",status=\"4xx\"} ", text);
        Assert.Contains("http_requests_total{method=\"GET\",route=\"unmatched\",status=\"4xx\"} ", text);
        Assert.Contains("http_request_duration_seconds_bucket{method=\"GET\",route=\"/v1/colors/{recordId}\",le=\"+Inf\"} ", text);
        Assert.Contains("\nhttp_requests_in_flight ", text);
        Assert.Contains("# TYPE dotnet_gc_heap_size_bytes gauge", text);
        Assert.DoesNotContain("/nada-", text);
        // The pool of the database, as Npgsql measures it
        Assert.Contains("\nnpgsql_db_client_connection", text);
    }

    [Fact]
    public async Task EveryResponseHasARequestId()
    {
        var reply = await Api.Get("/health");
        Assert.True(Guid.TryParse(reply.Header("X-Request-Id"), out _));
        reply = await Api.Send(HttpMethod.Get, "/health", null, null, "X-Request-Id", "pedido-42.a_b");
        Assert.Equal("pedido-42.a_b", reply.Header("X-Request-Id"));
        reply = await Api.Send(HttpMethod.Get, "/health", null, null, "X-Request-Id", "bad id");
        Assert.True(Guid.TryParse(reply.Header("X-Request-Id"), out _));
    }

    [Fact]
    public async Task NotFound()
    {
        (await Api.Get("/nada")).Problem(404, "not_found");
        (await Api.Get("/v1/nada")).Problem(404, "not_found");
    }

    [Fact]
    public async Task ABrowserGetsThePageOfThe404()
    {
        const string html = "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8";
        var reply = await Api.Send(HttpMethod.Get, "/nada/<b>", null, null, "X-Request-Id", "abc-123", "Accept", html);
        Assert.Equal(404, reply.Status);
        Assert.StartsWith("text/html", reply.ContentType);
        Assert.Equal("no-store", reply.Header("Cache-Control"));
        Assert.Equal("abc-123", reply.Header("X-Request-Id"));
        Assert.Contains("Página não encontrada", reply.Text);
        Assert.Contains("<code>abc-123</code>", reply.Text);
        Assert.DoesNotContain("<b>", reply.Text);
        var head = await Api.Send(HttpMethod.Head, "/nada", null, null, "Accept", html);
        Assert.Equal(404, head.Status);
        Assert.Empty(head.Text);
        (await Api.Send(HttpMethod.Get, "/nada", null, null, "Accept", "application/json")).Problem(404, "not_found");
        (await Api.Send(HttpMethod.Post, "/nada", null, null, "Accept", html)).Problem(404, "not_found");
    }

    [Fact]
    public async Task BadJsonIsABadRequest()
    {
        var reply = await Api.Post("/v1/auth/signin", new RawJson("{bad json"));
        Assert.Contains("JSON", (string?)reply.Problem(400, "bad_request")["detail"]);
        reply = await Api.Post("/v1/auth/signin", new RawJson("""{"email": [1]}"""));
        Assert.Equal("JSON inválido: o valor de 'email' deve ser um texto.", (string?)reply.Problem(400, "bad_request")["detail"]);
        reply = await Api.Post("/v1/auth/signin", new RawJson("[1]"));
        Assert.Equal("JSON inválido: o corpo deve ser um objeto.", (string?)reply.Problem(400, "bad_request")["detail"]);
        (await Api.Send(HttpMethod.Post, "/v1/auth/signin", new StringContent("x", System.Text.Encoding.UTF8, "text/plain")))
            .Problem(415, "unsupported_media_type");
    }
}
