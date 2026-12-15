using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Decisao.Api.Common.Security;

/// <summary>The account at the provider that an ID token proves</summary>
public sealed record SocialIdentity(string Provider, string Subject, string Email, bool EmailVerified);

/// <summary>
/// The sign in with Google and with Apple (02 §5.7). The client (the web, the app) signs the
/// person in at the provider and sends the ID token it got; this checks it: the RS256 signature by
/// a key of the provider (its JWKS, fetched and kept an hour), the issuer, one of our client ids
/// as the audience (GOOGLE_CLIENT_IDS, APPLE_CLIENT_IDS), the expiry and, when the client sent
/// one, the nonce. A provider without client ids is off.
/// </summary>
public sealed class SocialVerifier
{
    /// <summary>The providers known, in the order the clients show them</summary>
    public static readonly IReadOnlyList<string> Providers = ["google", "apple"];

    private sealed class Provider(string[] issuers, IReadOnlyList<string> clients, string jwksUrl)
    {
        public string[] Issuers { get; } = issuers;
        public IReadOnlyList<string> Clients { get; } = clients;
        public string JwksUrl { get; } = jwksUrl;
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public Dictionary<string, SecurityKey> Keys { get; set; } = [];
        public DateTime Fetched { get; set; } = DateTime.MinValue;
        public DateTime Attempted { get; set; } = DateTime.MinValue;
    }

    private readonly Dictionary<string, Provider> providers = [];
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly JsonWebTokenHandler handler = new();
    private readonly ILogger<SocialVerifier> log;

    public SocialVerifier(AppSettings settings, ILogger<SocialVerifier> log)
    {
        this.log = log;
        if (settings.GoogleClientIds.Count > 0)
        {
            providers["google"] = new Provider(["https://accounts.google.com", "accounts.google.com"], settings.GoogleClientIds,
                settings.GoogleJwksUrl);
        }
        if (settings.AppleClientIds.Count > 0)
        {
            providers["apple"] = new Provider(["https://appleid.apple.com"], settings.AppleClientIds, settings.AppleJwksUrl);
        }
    }

    /// <summary>The providers configured, in the order of <see cref="Providers"/></summary>
    public List<string> Enabled() => Providers.Where(providers.ContainsKey).ToList();

    public bool Configured(string provider) => providers.ContainsKey(provider);

    /// <summary>
    /// Checks the ID token of the provider; null when it does not check. The nonce, when given,
    /// must be the one in the token (as sent, or its SHA-256 in hex, as Apple's native sign in does).
    /// </summary>
    public async Task<SocialIdentity?> Verify(string provider, string token, string? nonce, CancellationToken ct)
    {
        if (!providers.TryGetValue(provider, out var p))
        {
            return null;
        }
        JsonWebToken jwt;
        try
        {
            jwt = new JsonWebToken(token);
        }
        catch (ArgumentException)
        {
            return null;
        }
        var key = await Key(p, jwt.Kid ?? "", ct);
        if (key is null)
        {
            return null;
        }
        var result = await handler.ValidateTokenAsync(jwt, new TokenValidationParameters
        {
            IssuerSigningKey = key,
            ValidIssuers = p.Issuers,
            ValidAudiences = p.Clients,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.FromSeconds(60),
            RequireExpirationTime = true,
            RequireSignedTokens = true,
        });
        if (!result.IsValid)
        {
            log.LogDebug("social token of {Provider} refused: {Error}", provider, result.Exception?.Message);
            return null;
        }
        if (!string.IsNullOrEmpty(nonce))
        {
            var got = jwt.TryGetPayloadValue<string>("nonce", out var n) ? n : "";
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(nonce)));
            if (string.IsNullOrEmpty(got) || (got != nonce && got != hash))
            {
                return null;
            }
        }
        var subject = jwt.Subject;
        if (string.IsNullOrEmpty(subject) || subject.Length > 255)
        {
            return null;
        }
        var email = jwt.TryGetPayloadValue<string>("email", out var e) && e is not null ? RuleExtensions.NormalizeEmail(e) : "";
        // Google answers a boolean; Apple a boolean or the text "true"
        var verified = jwt.TryGetPayloadValue<bool>("email_verified", out var flag)
            ? flag
            : jwt.TryGetPayloadValue<string>("email_verified", out var text) && text == "true";
        if (email.Length is 0 or > 255)
        {
            email = "";
            verified = false;
        }
        return new SocialIdentity(provider, subject, email, verified);
    }

    /// <summary>
    /// The key kid of the provider: from the keys kept, else from its JWKS again (at most once a
    /// minute, so tokens with unknown kids do not hammer the provider)
    /// </summary>
    private async Task<SecurityKey?> Key(Provider p, string kid, CancellationToken ct)
    {
        await p.Lock.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            if (p.Keys.TryGetValue(kid, out var kept) && now - p.Fetched < TimeSpan.FromHours(1))
            {
                return kept;
            }
            if (now - p.Attempted >= TimeSpan.FromMinutes(1) || now - p.Fetched >= TimeSpan.FromHours(1))
            {
                p.Attempted = now;
                try
                {
                    var json = await http.GetStringAsync(p.JwksUrl, ct);
                    p.Keys = new JsonWebKeySet(json).Keys.Where(k => k.Kty == "RSA" && k.Kid is not null)
                        .GroupBy(k => k.Kid).ToDictionary(g => g.Key, g => (SecurityKey)g.First());
                    p.Fetched = now;
                }
                catch (Exception error) when (error is HttpRequestException or TaskCanceledException or ArgumentException
                                                  or JsonException)
                {
                    log.LogWarning("Social sign in: the keys of the provider {Url}: {Error}", p.JwksUrl, error.Message);
                }
            }
            return p.Keys.GetValueOrDefault(kid);
        }
        finally
        {
            p.Lock.Release();
        }
    }
}
