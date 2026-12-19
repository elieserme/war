using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Infrastructure;

/// <summary>Pure-BCL RS256 JWKS + ID token issuer simulating Google and Apple sign-in</summary>
public sealed class FakeIdp : IAsyncDisposable
{
    public const string GoogleClient = "web.apps.googleusercontent.com";
    public const string AppleClient = "net.decisao.app";

    private readonly WebApplication _app;
    private readonly RSA _rsa = RSA.Create(2048);
    public string Url { get; private set; } = string.Empty;

    private FakeIdp()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        var parameters = _rsa.ExportParameters(false);
        var jwks = JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new
                {
                    kty = "RSA",
                    alg = "RS256",
                    use = "sig",
                    kid = "k1",
                    n = Base64Url(parameters.Modulus!),
                    e = Base64Url(parameters.Exponent!),
                },
            },
        });
        _app.MapGet("/", () => Results.Text(jwks, "application/json"));
    }

    public static async Task<FakeIdp> Start()
    {
        var fake = new FakeIdp();
        await fake._app.StartAsync();
        fake.Url = fake._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return fake;
    }

    public Task<TestApi> Api(ApiFixture fixture) => fixture.Start(
        "GOOGLE_CLIENT_IDS", "other.apps.googleusercontent.com, " + GoogleClient,
        "APPLE_CLIENT_IDS", AppleClient,
        "GOOGLE_JWKS_URL", Url,
        "APPLE_JWKS_URL", Url);

    public string Token(string provider, string subject, string? email, params (string Name, object? Value)[] changes)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object?>
        {
            ["iss"] = "https://accounts.google.com",
            ["aud"] = GoogleClient,
            ["sub"] = subject,
            ["email"] = email,
            ["email_verified"] = true,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddHours(1).ToUnixTimeSeconds(),
        };
        if (provider == "apple")
        {
            claims["iss"] = "https://appleid.apple.com";
            claims["aud"] = AppleClient;
            claims["email_verified"] = "true";
        }
        foreach (var (name, value) in changes)
            claims[name] = value;

        var payload = claims.Where(c => c.Value is not null).ToDictionary(c => c.Key, c => c.Value!);
        var headerJson = JsonSerializer.Serialize(new { alg = "RS256", typ = "JWT", kid = "k1" });
        var payloadJson = JsonSerializer.Serialize(payload);
        var signingInput = Base64Url(Encoding.UTF8.GetBytes(headerJson)) + "." + Base64Url(Encoding.UTF8.GetBytes(payloadJson));
        var sig = _rsa.SignData(Encoding.UTF8.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return signingInput + "." + Base64Url(sig);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _rsa.Dispose();
    }
}
