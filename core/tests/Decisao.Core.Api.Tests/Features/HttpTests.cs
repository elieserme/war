using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Response compression (zstd, br, gzip) and Kestrel HTTP/2 + HTTP/1.1 protocols.</summary>
[Collection("api")]
public sealed class HttpTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task RequestAndSecurityHeadersSurviveErrorsAndStayLocalToTheRequest()
    {
        var owner = await Api.SignUp("Loja A");
        await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
        {
            var id = $"trace-{i}";
            var reply = await Api.Send(HttpMethod.Get, "/v1/auth/me", null, i % 2 == 0 ? owner : null, "X-Request-Id", id);
            Assert.Equal(i % 2 == 0 ? 200 : 401, reply.Status);
            Assert.Equal(id, reply.Header("X-Request-Id"));
            Assert.Equal("no-store", reply.Header("Cache-Control"));
            Assert.Equal("nosniff", reply.Header("X-Content-Type-Options"));
        }));
    }

    private static byte[] Decompress(string? encoding, byte[] body) => encoding switch
    {
        null => body,
        "zstd" => new ZstdSharp.Decompressor().Unwrap(body).ToArray(),
        "br" => Read(new BrotliStream(new MemoryStream(body), CompressionMode.Decompress)),
        "gzip" => Read(new GZipStream(new MemoryStream(body), CompressionMode.Decompress)),
        _ => throw new InvalidOperationException("encoding " + encoding),
    };

    private static byte[] Read(Stream stream)
    {
        using var output = new MemoryStream();
        using (stream)
            stream.CopyTo(output);
        return output.ToArray();
    }

    private Task<Reply> Get(string path, string acceptEncoding, Session? session = null) =>
        Api.Send(HttpMethod.Get, path, null, session, "Accept-Encoding", acceptEncoding);

    [Theory]
    [InlineData("zstd", "zstd")]
    [InlineData("br", "br")]
    [InlineData("gzip", "gzip")]
    [InlineData("gzip, deflate, br, zstd", "zstd")]
    [InlineData("gzip, br", "br")]
    [InlineData("zstd;q=0.5, gzip", "gzip")]
    [InlineData("*", "zstd")]
    [InlineData("identity", null)]
    [InlineData("deflate", null)]
    public async Task AListIsCompressedAsTheCallerAccepts(string accept, string? expected)
    {
        var session = await Api.SignUp("Loja Comprimida " + accept.Length);
        var plain = await Api.Get("/v1/units", session);
        plain.Expect(200);
        var reply = await Get("/v1/units", accept, session);
        Assert.Equal(200, reply.Status);
        Assert.Equal(expected, reply.Header("Content-Encoding"));
        Assert.Contains("Accept-Encoding", reply.Header("Vary") ?? "");
        Assert.Equal(plain.Text, Encoding.UTF8.GetString(Decompress(expected, reply.Bytes)));
    }

    [Theory]
    [InlineData("zstd")]
    [InlineData("br")]
    [InlineData("gzip")]
    [InlineData(null)]
    public async Task TheOpenApiDocumentGoesPrecompressed(string? encoding)
    {
        var reply = await Get("/openapi/v1.json", encoding ?? "identity");
        Assert.Equal(200, reply.Status);
        Assert.Equal(encoding, reply.Header("Content-Encoding"));
        var plain = Decompress(encoding, reply.Bytes);
        var document = JsonNode.Parse(plain)!;
        Assert.Equal("/", (string?)document["servers"]![0]!["url"]);
        if (encoding is not null)
        {
            var identity = await Get("/openapi/v1.json", "identity");
            Assert.Equal(identity.Bytes, plain);
            // Preserve the byte budget per operation from the 531-operation contract.
            var operations = document["paths"]!.AsObject().Sum(path => path.Value!.AsObject().Count);
            var budget = (encoding == "gzip" ? 60_000 : 45_000) * operations / 531;
            var limit = encoding == "gzip" ? Math.Min(budget, plain.Length * 8 / 100) : budget;
            Assert.True(reply.Bytes.Length < limit, $"{encoding}: {reply.Bytes.Length} bytes");
        }
    }

    [Fact]
    public async Task CompressedReportCatalogReflectsTheCurrentMembership()
    {
        var owner = await Api.SignUp("Loja A");
        var technician = await Api.Member(owner, "technician");
        var plain = await Get("/v1/reports", "identity", owner);
        plain.Expect(200);
        Assert.Contains("stock-position", JsonNode.Parse(plain.Bytes)!.All("id"));
        foreach (var encoding in new[] { "gzip", "br", "zstd" })
        {
            var full = await Get("/v1/reports", encoding, owner);
            Assert.Equal(200, full.Status);
            Assert.Equal(encoding, full.Header("Content-Encoding"));
            Assert.Contains("Accept-Encoding", full.Header("Vary") ?? "");
            Assert.Equal(plain.Bytes, Decompress(encoding, full.Bytes));

            var filtered = await Get("/v1/reports", encoding, technician);
            Assert.Equal(200, filtered.Status);
            var catalog = JsonNode.Parse(Decompress(filtered.Header("Content-Encoding"), filtered.Bytes));
            Assert.DoesNotContain("stock-position", catalog!.All("id"));
        }
        Assert.Equal(401, (await Get("/v1/reports", "gzip")).Status);
    }

    [Fact]
    public async Task AProblemIsCompressedToo()
    {
        var reply = await Get("/v1/units", "gzip");
        Assert.Equal(401, reply.Status);
        Assert.Equal("gzip", reply.Header("Content-Encoding"));
        Assert.StartsWith("application/problem+json", reply.ContentType);
        Assert.Equal("unauthorized", (string?)JsonNode.Parse(Decompress("gzip", reply.Bytes))!["code"]);
    }

    [Fact]
    public void TheEncodingIsChosenByWeightThenByOrder()
    {
        Assert.Equal("zstd", Compression.Choose("gzip, zstd, br", Compression.Encodings));
        Assert.Equal("gzip", Compression.Choose("gzip;q=1, zstd;q=0.9", Compression.Encodings));
        Assert.Null(Compression.Choose("", Compression.Encodings));
        Assert.Null(Compression.Choose("gzip;q=0", Compression.Encodings));
        Assert.Null(Compression.Choose("*;q=0", Compression.Encodings));
        Assert.Equal("br", Compression.Choose("*, zstd;q=0", Compression.Encodings));
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static (string Cert, string Key, X509Certificate2 Certificate) Certificate(string directory)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var cert = Path.Combine(directory, "tls.crt");
        var pem = Path.Combine(directory, "tls.key");
        File.WriteAllText(cert, certificate.ExportCertificatePem());
        File.WriteAllText(pem, key.ExportPkcs8PrivateKeyPem());
        return (cert, pem, certificate);
    }

    private static HttpClient Client(X509Certificate2? trusted) => new(new SocketsHttpHandler
    {
        SslOptions = { RemoteCertificateValidationCallback = (_, c, _, _) => c is not null && trusted is not null && c.GetCertHashString() == trusted.GetCertHashString() },
    });

    private static HttpRequestMessage Request(string url, Version version, string? acceptEncoding = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url) { Version = version, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        if (acceptEncoding is not null)
            request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        return request;
    }

    [Fact]
    public async Task OverHttpsTheApiSpeaksHttp2AndHttp11()
    {
        var directory = Directory.CreateTempSubdirectory("decisao-tls-").FullName;
        try
        {
            var (cert, key, certificate) = Certificate(directory);
            var port = FreePort();
            await using var api = await fixture.Start(kestrel: true, "PORT", port.ToString(), "TLS_CERT_FILE", cert, "TLS_KEY_FILE", key);
            using var client = Client(certificate);
            var url = $"https://localhost:{port}/openapi/v1.json";
            foreach (var version in new[] { HttpVersion.Version20, HttpVersion.Version11 })
            {
                using var response = await client.SendAsync(Request(url, version, "zstd"));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(version, response.Version);
                Assert.Equal("zstd", string.Join(",", response.Content.Headers.ContentEncoding));
                Assert.Contains("max-age", string.Join(",", response.Headers.GetValues("Strict-Transport-Security")));
                Decompress("zstd", await response.Content.ReadAsByteArrayAsync());
            }
            using var health = await client.SendAsync(Request($"https://localhost:{port}/health", HttpVersion.Version20, "br"));
            Assert.Equal(HttpVersion.Version20, health.Version);
            Assert.Equal("br", string.Join(",", health.Content.Headers.ContentEncoding));
            Assert.Equal("UP", (string?)JsonNode.Parse(Decompress("br", await health.Content.ReadAsByteArrayAsync()))!["status"]);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InClearTextTheApiSpeaksHttp11Only()
    {
        var port = FreePort();
        await using var api = await fixture.Start(kestrel: true, "PORT", port.ToString());
        using var client = Client(null);
        var url = $"http://localhost:{port}/health/live";
        using (var response = await client.SendAsync(Request(url, HttpVersion.Version11, "gzip")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(HttpVersion.Version11, response.Version);
        }
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.SendAsync(Request(url, HttpVersion.Version20)));
    }
}
