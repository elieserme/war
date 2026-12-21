using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Api.Tests.Infrastructure;
using Decisao.Api.Tests.OpenApi;

namespace Decisao.Api.Tests.Features;

/// <summary>The OpenAPI document generated from the endpoints, and the Scalar page that reads it</summary>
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
        // Every reference points at a schema of the document
        var schemas = doc["components"]!["schemas"]!.AsObject();
        foreach (Match reference in Regex.Matches(doc.ToJsonString(), "\"#/components/schemas/([^\"]+)\""))
        {
            Assert.True(schemas.ContainsKey(reference.Groups[1].Value), "no schema " + reference.Groups[1].Value);
        }
        // The names of the JSON of the API (camelCase), the token and the errors
        Assert.NotNull(schemas["AuthResponse"]!["properties"]!["accessToken"]);
        Assert.Equal("[]", doc["paths"]!["/v1/auth/signin"]!["post"]!["security"]!.ToJsonString());
        Assert.Equal("""[{"Bearer":[]}]""", doc["paths"]!["/v1/colors"]!["get"]!["security"]!.ToJsonString());
        Assert.Equal("#/components/schemas/Problem",
            (string?)doc["paths"]!["/v1/colors"]!["post"]!["responses"]!["422"]!["content"]!["application/problem+json"]!["schema"]!["$ref"]);
        Assert.False(schemas.ContainsKey("ErrorResponse"));
        Assert.Equal("Colors", (string?)doc["paths"]!["/v1/colors/{id}"]!["get"]!["tags"]![0]);
        // An upload is a form with the file
        var form = doc["paths"]!["/v1/products/{id}/images"]!["post"]!["requestBody"]!["content"]!["multipart/form-data"]!["schema"]!;
        Assert.Equal("binary", (string?)form["properties"]!["file"]!["format"]);
        Assert.NotNull(form["properties"]!["altText"]);
        var page = await Api.Get("/docs/");
        Assert.Equal(200, page.Status);
        Assert.Contains("openapi/v1.json", page.Text);
        // Scalar is served by the API itself, no CDN
        Assert.Equal(200, (await Api.Get("/docs/scalar.js")).Status);
    }

    /// <summary>
    /// The document the API serves (Common/Http/openapi.json, a file of the build) is the one
    /// FastEndpoints.Swagger makes from the endpoints, with OpenApiConventions. After a change of
    /// the endpoints: OPENAPI_WRITE=1 dotnet test --filter OpenApiTests writes it again.
    /// </summary>
    [Fact]
    public async Task TheServedDocumentIsTheOneOfTheEndpoints()
    {
        await using var api = await fixture.Start(false, OpenApiConventions.Register);
        var generated = await OpenApiConventions.Generate(api.Services);
        var served = (await api.Get("/openapi/v1.json")).Text;
        if (generated != served && Environment.GetEnvironmentVariable("OPENAPI_WRITE") is { Length: > 0 })
        {
            var file = Path.Combine(Source(), "src", "Decisao.Api", "Common", "Http", "openapi.json");
            await File.WriteAllTextAsync(file, generated);
            Assert.Fail($"Wrote {file}: build and run the tests again.");
        }
        Assert.True(generated == served,
            "Common/Http/openapi.json is not the document of the endpoints: OPENAPI_WRITE=1 dotnet test --filter OpenApiTests");
    }

    /// <summary>backend/, from the folder of the tests' build</summary>
    private static string Source()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Decisao.slnx")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("Decisao.slnx not found above " + AppContext.BaseDirectory);
    }

    /// <summary>
    /// The routes are those of the Go API, whose document is the contract (Contract/openapi.json,
    /// written by backend/contract.sh): every route of one is served by the other, the parameter
    /// names aside, but the ones Contract/pending.txt still lists as owed
    /// </summary>
    [Fact]
    public async Task TheRoutesAreTheOnesOfTheGoContract()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Contract");
        var go = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "openapi.json")))!;
        var pending = (await File.ReadAllLinesAsync(Path.Combine(folder, "pending.txt")))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#')).ToHashSet();
        var generated = (await Api.Get("/openapi/v1.json")).Expect(200);
        if (Environment.GetEnvironmentVariable("CONTRACT_DUMP") is { Length: > 0 } dump)
        {
            await File.WriteAllTextAsync(dump, generated.ToJsonString());
        }
        var (contract, served) = (Operations(go), Operations(generated));
        // Listed as owed: of the contract, and not served yet
        Assert.Empty(pending.Except(contract).Order());
        Assert.Empty(pending.Intersect(served).Order());
        Assert.Empty(contract.Except(served).Except(pending).Order());
        Assert.Empty(served.Except(contract).Order());
        // The same routes are public
        var owed = Public(go).Where(pending.Contains).ToHashSet();
        Assert.Equal(Public(go).Except(owed).Order(), Public(generated).Order());
    }
}
