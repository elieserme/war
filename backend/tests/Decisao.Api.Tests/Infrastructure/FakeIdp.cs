using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Decisao.Api.Tests.Infrastructure;

/// <summary>
/// Google and Apple as the tests see them (02 §5.7): a key of its own, served as the JWKS of both
/// providers (GOOGLE_JWKS_URL, APPLE_JWKS_URL), that signs the ID tokens of the tests
/// </summary>
public sealed class FakeIdp : IAsyncDisposable
{
    public const string GoogleClient = "web.apps.googleusercontent.com";
    public const string AppleClient = "net.decisao.app";

    private readonly WebApplication app;
    private readonly RSA rsa = RSA.Create(2048);
    public string Url { get; private set; } = "";

    private FakeIdp()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        app = builder.Build();
        var parameters = rsa.ExportParameters(false);
        var jwks = JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new
                {
                    kty = "RSA", alg = "RS256", use = "sig", kid = "k1", n = Base64UrlEncoder.Encode(parameters.Modulus),
                    e = Base64UrlEncoder.Encode(parameters.Exponent),
                },
            },
        });
        app.MapGet("/", () => Results.Text(jwks, "application/json"));
    }

    public static async Task<FakeIdp> Start()
    {
        var fake = new FakeIdp();
        await fake.app.StartAsync();
        fake.Url = fake.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return fake;
    }

    /// <summary>The API of the tests with both providers on, their keys at this fake</summary>
    public Task<TestApi> Api(ApiFixture fixture) => fixture.Start("GOOGLE_CLIENT_IDS", "other.apps.googleusercontent.com, " + GoogleClient,
        "APPLE_CLIENT_IDS", AppleClient, "GOOGLE_JWKS_URL", Url, "APPLE_JWKS_URL", Url);

    /// <summary>An ID token of the provider for the subject and the e-mail, with claims changed (null removes one)</summary>
    public string Token(string provider, string subject, string? email, params (string Name, object? Value)[] changes)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object?>
        {
            ["iss"] = "https://accounts.google.com", ["aud"] = GoogleClient, ["sub"] = subject, ["email"] = email,
            ["email_verified"] = true, ["iat"] = now.ToUnixTimeSeconds(), ["exp"] = now.AddHours(1).ToUnixTimeSeconds(),
        };
        if (provider == "apple")
        {
            claims["iss"] = "https://appleid.apple.com";
            claims["aud"] = AppleClient;
            claims["email_verified"] = "true";
        }
        foreach (var (name, value) in changes)
        {
            claims[name] = value;
        }
        var payload = claims.Where(c => c.Value is not null).ToDictionary(c => c.Key, c => c.Value!);
        var key = new RsaSecurityKey(rsa) { KeyId = "k1" };
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Claims = payload, SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        });
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        rsa.Dispose();
    }
}
