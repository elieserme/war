using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Decisao.Api.Smoke;

/// <summary>
/// The smoke test of the image (09 §8): the image the CI built, up with PostgreSQL, RustFS and
/// Mailpit (docker-compose.smoke.yml), called over HTTP as a client would. It checks what the
/// tests of Decisao.Api.Tests cannot, as they run the code without the image: the API starts
/// and migrates an empty database as a role that is not a superuser, answers only by its
/// domain, compresses, writes the image to the S3, makes the PDF, and the outbox job sends the
/// e-mail over SMTP. Skipped without SMOKE_API_URL.
///
///   SMOKE_API_URL     the API by its domain (http://localhost:18080)
///   SMOKE_MAIL_URL    the HTTP API of Mailpit (http://localhost:18025)
/// </summary>
public sealed class SmokeTests
{
    private static readonly string ApiUrl = (Environment.GetEnvironmentVariable("SMOKE_API_URL") ?? "").TrimEnd('/');

    private static readonly string MailUrl =
        (Environment.GetEnvironmentVariable("SMOKE_MAIL_URL") is { Length: > 0 } mail ? mail : "http://localhost:18025").TrimEnd('/');

    // No automatic decompression: the test reads Content-Encoding itself
    private static readonly HttpClient Client = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private sealed record Reply(int Status, HttpResponseMessage Message, byte[] Body)
    {
        public string Text => Encoding.UTF8.GetString(Body);

        public JsonNode Json => JsonNode.Parse(Text) ?? throw new Xunit.Sdk.XunitException($"not JSON ({Status}): {Text}");

        public string? Header(string name) =>
            Message.Headers.TryGetValues(name, out var v) ? string.Join(",", v)
            : Message.Content.Headers.TryGetValues(name, out var c) ? string.Join(",", c) : null;
    }

    private static async Task<Reply> Call(HttpMethod method, string target, HttpContent? body = null, string? token = null,
        params string[] headers)
    {
        using var request = new HttpRequestMessage(method, target) { Content = body };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        for (var i = 0; i + 1 < headers.Length; i += 2)
        {
            request.Headers.TryAddWithoutValidation(headers[i], headers[i + 1]);
        }
        var response = await Client.SendAsync(request);
        return new Reply((int)response.StatusCode, response, await response.Content.ReadAsByteArrayAsync());
    }

    private static void Expect(Reply reply, int status, string what) =>
        Assert.True(reply.Status == status,
            $"{what}: {reply.Status}, want {status} (requestId {reply.Header("X-Request-Id")}): {reply.Text}");

    private static Task<Reply> PostJson(string path, object body, string? token = null) =>
        Call(HttpMethod.Post, ApiUrl + path, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), token);

    /// <summary>A valid alphanumeric CNPJ for this run</summary>
    private static string Cnpj()
    {
        var value = "S" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4))[..7] + "0001"; // the base and the branch
        for (var round = 0; round < 2; round++)
        {
            int weight = value.Length - 7, total = 0;
            foreach (var c in value)
            {
                total += (c - 48) * weight;
                weight = weight == 2 ? 9 : weight - 1;
            }
            var rest = total % 11;
            value += rest < 2 ? "0" : (11 - rest).ToString();
        }
        return value;
    }

    /// <summary>A 400x300 PNG of a gradient (written by hand: no imaging library in the test)</summary>
    private static byte[] Photo()
    {
        const int width = 400, height = 300;
        var raw = new byte[height * (1 + width * 4)];
        for (var y = 0; y < height; y++)
        {
            var row = y * (1 + width * 4); // filter 0, then RGBA
            for (var x = 0; x < width; x++)
            {
                var p = row + 1 + x * 4;
                raw[p] = (byte)x;
                raw[p + 1] = (byte)y;
                raw[p + 2] = 90;
                raw[p + 3] = 255;
            }
        }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        Chunk(png, "IHDR", header);
        using (var data = new MemoryStream())
        {
            using (var z = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
            {
                z.Write(raw);
            }
            Chunk(png, "IDAT", data.ToArray());
        }
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        var typed = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        png.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(typed));
        png.Write(number);
    }

    /// <summary>The CRC-32 of a PNG chunk (ISO 3309)</summary>
    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }
        return crc ^ 0xFFFFFFFFu;
    }

    [SkippableSmoke]
    public async Task TheImage()
    {
        // The API is up and its database answers: up to 2 minutes for the first start, which
        // migrates the empty database
        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (true)
        {
            try
            {
                using var response = await Client.GetAsync(ApiUrl + "/health/ready");
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    break;
                }
            }
            catch (HttpRequestException) when (DateTime.UtcNow < deadline)
            {
            }
            Assert.True(DateTime.UtcNow < deadline, $"{ApiUrl}/health/ready did not answer 200 in 2 minutes");
            await Task.Delay(2000);
        }
        var ready = await Call(HttpMethod.Get, ApiUrl + "/health/ready");
        Expect(ready, 200, "/health/ready");
        Assert.Contains("\"UP\"", ready.Text);

        // Only by its domain (API_DOMAIN=localhost): by the IP, 403
        var forbidden = await Call(HttpMethod.Get, ApiUrl.Replace("localhost", "127.0.0.1") + "/v1/enums");
        Expect(forbidden, 403, "the API by its IP");
        Assert.Contains("forbidden_host", forbidden.Text);

        // The document, compressed
        var doc = await Call(HttpMethod.Get, ApiUrl + "/openapi/v1.json", null, null, "Accept-Encoding", "gzip");
        Expect(doc, 200, "/openapi/v1.json");
        Assert.Equal("gzip", doc.Header("Content-Encoding"));

        // Signup: the migrations ran and the company is seeded
        var email = $"smoke+{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}@decisao.test";
        var signup = await PostJson("/v1/auth/signup", new
        {
            user = new { name = "Fumaça", email, password = "Senha@Smoke2026", acceptTerms = true },
            company = new { cnpj = Cnpj(), legalName = "Loja Fumaça LTDA", tradeName = "Loja Fumaça" },
        });
        Expect(signup, 201, "signup");
        var token = (string)signup.Json["accessToken"]!;

        // The image goes to RustFS and is read back by its public URL as a JPEG
        var category = await PostJson("/v1/product-categories", new { name = "Fumaça" }, token);
        Expect(category, 201, "category");
        var id = (string)category.Json["id"]!;
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Photo());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "c.png");
        var uploaded = await Call(HttpMethod.Put, $"{ApiUrl}/v1/product-categories/{id}/image", form, token);
        Expect(uploaded, 200, "upload");
        var imageUrl = (string)uploaded.Json["imageUrl"]!;
        var stored = await Call(HttpMethod.Get, imageUrl);
        Expect(stored, 200, $"the image in the S3 ({imageUrl})");
        Assert.True(stored.Body.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }), "the image in the S3 is not a JPEG");

        // A report in PDF, made by the image
        var units = await Call(HttpMethod.Get, ApiUrl + "/v1/units?code=UN", null, token);
        Expect(units, 200, "units");
        var list = units.Json.AsArray();
        Assert.Single(list);
        var product = await PostJson("/v1/products", new
        {
            sku = "SMOKE-1", name = "Produto de fumaça", unitId = (string)list[0]!["id"]!, categoryId = id, salePrice = "19.90",
        }, token);
        Expect(product, 201, "product");
        var pdf = await Call(HttpMethod.Get, ApiUrl + "/v1/reports/price-list?format=pdf", null, token);
        Expect(pdf, 200, "price list in PDF");
        Assert.Equal("application/pdf", pdf.Header("Content-Type"));
        Assert.True(pdf.Body.AsSpan().StartsWith("%PDF-"u8), "price list is not a PDF");

        // The welcome e-mail: the outbox job sends it over SMTP within a run or two (10 s each)
        deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var found = await Call(HttpMethod.Get, MailUrl + "/api/v1/search?query=" + Uri.EscapeDataString("to:" + email));
            Expect(found, 200, "Mailpit");
            var messages = found.Json["messages"]?.AsArray() ?? [];
            if (messages.Count > 0)
            {
                Assert.Contains("Loja Fumaça", (string?)messages[0]!["Subject"] ?? "");
                break;
            }
            Assert.True(DateTime.UtcNow < deadline, $"no e-mail to {email} in Mailpit after 60 s");
            await Task.Delay(2000);
        }
    }
}

/// <summary>A test that runs only with SMOKE_API_URL (the image up by docker-compose.smoke.yml)</summary>
public sealed class SkippableSmokeAttribute : FactAttribute
{
    public SkippableSmokeAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SMOKE_API_URL")))
        {
            Skip = "SMOKE_API_URL is not set (docker-compose.smoke.yml)";
        }
    }
}
