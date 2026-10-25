using System.Text.RegularExpressions;
using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Core;

// Every failure is application/problem+json with the request id (02 §8.2)
public sealed partial class ProblemTest(ApiFactory factory) : ApiTest(factory)
{
    [GeneratedRegex("^[0-9a-f-]{36}$")]
    private static partial Regex RequestId();

    // Every body stops at 11 MB (MAX_BODY_BYTES); an upload between 10 and 11 MB gets the
    // 413 of the image instead, which says the limit of the file
    [Fact]
    public async Task TooLargeBodies()
    {
        var owner = await Api.Signup("Loja A");
        var json = "{\"name\":\"" + new string('a', 12 * 1024 * 1024) + "\"}";
        (await Api.Send(HttpMethod.Post, "/v1/colors", json, owner.AccessToken)).Problem(413, "payload_too_large");

        var product = await Product(owner, "P1");
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[10 * 1024 * 1024 + 512 * 1024]);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "grande.png");
        var upload = (await Api.Send(HttpMethod.Put, $"/v1/products/{product}/image", null, owner.AccessToken, r => r.Content = form))
            .Problem(413, "payload_too_large");
        Assert.Contains("10 MB", upload.S("detail"));
    }

    [Fact]
    public async Task EveryResponseHasARequestId()
    {
        var reply = await Api.Get("/q/health");
        Assert.Equal(200, reply.Code);
        Assert.Matches(RequestId(), reply.Header("X-Request-Id")!);
        // The client's id is kept when it is a safe token, and replaced when it is not
        reply = await Api.Send(HttpMethod.Get, "/q/health", configure: r => r.Headers.Add("X-Request-Id", "pedido-42.a_b"));
        Assert.Equal("pedido-42.a_b", reply.Header("X-Request-Id"));
        reply = await Api.Send(HttpMethod.Get, "/q/health", configure: r => r.Headers.TryAddWithoutValidation("X-Request-Id", "bad id"));
        Assert.Matches(RequestId(), reply.Header("X-Request-Id")!);
    }

    [Fact]
    public async Task TheProblemCarriesTheRequestIdOfTheHeader()
    {
        var reply = await Api.Send(HttpMethod.Get, "/v1/colors", configure: r => r.Headers.Add("X-Request-Id", "rastreio-1"));
        var body = reply.Problem(401, "unauthorized");
        Assert.Equal("rastreio-1", reply.Header("X-Request-Id"));
        Assert.Equal("https://decisao.net/errors/unauthorized", body["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task NotFound()
    {
        var owner = await Api.Signup("Loja A");
        (await Api.Get("/v1/nada", owner)).Problem(404, "not_found");
        (await Api.Get("/v1/colors/" + Api.UuidV7(), owner)).Problem(404, "not_found");
        (await Api.Delete("/v1/colors/" + Api.UuidV7(), owner)).Problem(404, "not_found");
        (await Api.Get("/nada")).Problem(404, "not_found");
    }

    [Fact]
    public async Task BadRequests()
    {
        var owner = await Api.Signup("Loja A");
        (await Api.Get("/v1/colors/abc", owner)).Problem(400, "bad_request");
        (await Api.Get("/v1/users/abc", owner)).Problem(400, "bad_request");
        Assert.Contains("nope", (await Api.Get("/v1/colors?sort=nope", owner)).Problem(400, "bad_request")["detail"]!.GetValue<string>());
        Assert.Contains("nope", (await Api.Get("/v1/colors?nope=1", owner)).Problem(400, "bad_request")["detail"]!.GetValue<string>());
        (await Api.Get("/v1/colors?page=-1", owner)).Problem(400, "bad_request");
        Assert.Contains("JSON", (await Api.Post("/v1/colors", "{bad json", owner)).Problem(400, "bad_request")["detail"]!.GetValue<string>());
        (await Api.Post("/v1/colors", "{\"name\": [1]}", owner)).Problem(400, "bad_request");
        // Only UUID v7 ids are taken
        Assert.Contains("version 7", (await Api.Put("/v1/colors/" + Guid.NewGuid(), "{\"name\": \"x\"}", owner))
            .Problem(400, "bad_request")["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task WrongMethodOrType()
    {
        var owner = await Api.Signup("Loja A");
        (await Api.Delete("/v1/colors", owner)).Problem(405, "method_not_allowed");
        (await Api.Send(HttpMethod.Post, "/v1/colors", null, owner.AccessToken,
            r => r.Content = new StringContent("x", System.Text.Encoding.UTF8, "text/plain"))).Problem(415, "unsupported_media_type");
    }
}
