using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The OpenAPI document served by the API and the Scalar page, checked against the Core v1 contract</summary>
[Collection("api")]
public sealed partial class OpenApiTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();

    private static HashSet<string> Operations(JsonNode document) =>
        document["paths"]!.AsObject()
            .SelectMany(path => path.Value!.AsObject().Where(m => m.Key != "parameters")
                .Select(m => m.Key + " " + Parameter().Replace(path.Key, "{}")))
            .ToHashSet();

    private static IEnumerable<string> Public(JsonNode document) =>
        document["paths"]!.AsObject().SelectMany(path => path.Value!.AsObject()
            .Where(m => m.Key != "parameters" && m.Value!["security"] is JsonArray { Count: 0 })
            .Select(m => m.Key + " " + Parameter().Replace(path.Key, "{}")));

    [Fact]
    public async Task TheRegisteredRouterEndpointsMatchTheCoreContract()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Contract");
        var reference = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "openapi.json")))!;
        var contract = Operations(reference);

        var dataSource = Api.Services.GetRequiredService<EndpointDataSource>();
        var registered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in dataSource.Endpoints.OfType<RouteEndpoint>())
        {
            var raw = endpoint.RoutePattern.RawText;
            if (string.IsNullOrEmpty(raw)) continue;
            if (!raw.StartsWith('/')) raw = "/" + raw;
            if (raw.StartsWith("/openapi", StringComparison.Ordinal) || raw.StartsWith("/docs", StringComparison.Ordinal))
                continue;
            var normalized = Parameter().Replace(raw, "{}").TrimEnd('/');
            if (normalized.Length == 0) normalized = "/";
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];
            foreach (var m in methods)
                registered.Add(m.ToLowerInvariant() + " " + normalized);
        }

        Assert.Empty(contract.Except(registered).Order());
        Assert.Empty(registered.Except(contract).Order());
    }

    [Fact]
    public async Task TheDocumentHasTheRoutesAndTheirSchemas()
    {
        var doc = (await Api.Get("/openapi/v1.json")).Expect(200);
        Assert.Equal("/", (string?)doc["servers"]![0]!["url"]);
        var paths = Operations(doc);
        foreach (var path in new[]
        {
            "post /v1/auth/signin", "get /v1/colors", "get /v1/colors/{}", "get /v1/brands/{}/revisions", "get /v1/users/{}",
            "get /v1/permissions", "get /v1/product-categories/tree", "put /v1/products/{}/images/order", "get /v1/partners/lookup",
            "get /v1/stock/balances", "post /v1/stock/movements/{}/reverse", "post /v1/stock/transfers/{}/complete",
            "get /v1/financial-accounts/{}/statement", "post /v1/financial-installments/settle-batch",
            "post /v1/sales-orders/calculate", "get /v1/cash-sessions/current", "get /v1/service-orders/board",
            "get /v1/reports/{}", "get /v1/dashboard/summary", "get /v1/utils/cep/{}", "get /v1/utils/banks",
        })
        {
            Assert.Contains(path, paths);
        }
        var schemas = doc["components"]!["schemas"]!.AsObject();
        foreach (Match reference in Regex.Matches(doc.ToJsonString(), "\"#/components/schemas/([^\"]+)\""))
        {
            Assert.True(schemas.ContainsKey(reference.Groups[1].Value), "no schema " + reference.Groups[1].Value);
        }
        Assert.NotNull(schemas["AuthResponse"]!["properties"]!["accessToken"]);
        Assert.Equal("[]", doc["paths"]!["/v1/auth/signin"]!["post"]!["security"]!.ToJsonString());
        Assert.Equal("""[{"Bearer":[]}]""", doc["paths"]!["/v1/colors"]!["get"]!["security"]!.ToJsonString());
        Assert.Equal("#/components/schemas/Problem",
            (string?)doc["paths"]!["/v1/colors"]!["post"]!["responses"]!["422"]!["content"]!["application/problem+json"]!["schema"]!["$ref"]);
        Assert.False(schemas.ContainsKey("ErrorResponse"));
        Assert.Equal("Colors", (string?)doc["paths"]!["/v1/colors/{id}"]!["get"]!["tags"]![0]);
        var form = doc["paths"]!["/v1/products/{id}/images"]!["post"]!["requestBody"]!["content"]!["multipart/form-data"]!["schema"]!;
        Assert.Equal("binary", (string?)form["properties"]!["file"]!["format"]);
        Assert.NotNull(form["properties"]!["altText"]);
        var page = await Api.Get("/docs");
        Assert.True(page.Status is 200 or 301 or 302, $"expected /docs 200/301/302, got {page.Status}");
        if (page.Status is 301 or 302)
            page = await Api.Get("/docs/");
        Assert.Equal(200, page.Status);
        Assert.Contains("openapi/v1.json", page.Text);
    }

    [Fact]
    public async Task TheRoutesAreTheOnesOfTheCoreContract()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Contract");
        var reference = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "openapi.json")))!;
        var pending = (await File.ReadAllLinesAsync(Path.Combine(folder, "pending.txt")))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToHashSet();
        var generated = (await Api.Get("/openapi/v1.json")).Expect(200);
        if (Environment.GetEnvironmentVariable("CONTRACT_DUMP") is { Length: > 0 } dump)
            await File.WriteAllTextAsync(dump, generated.ToJsonString());

        var (contract, served) = (Operations(reference), Operations(generated));
        Assert.Empty(pending.Except(contract).Order());
        Assert.Empty(pending.Intersect(served).Order());
        Assert.Empty(contract.Except(served).Except(pending).Order());
        Assert.Empty(served.Except(contract).Order());

        var owed = Public(reference).Where(pending.Contains).ToHashSet();
        Assert.Equal(Public(reference).Except(owed).Order(), Public(generated).Order());
    }
}
