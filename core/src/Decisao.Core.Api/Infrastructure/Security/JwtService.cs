using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Infrastructure.Security;

public sealed record JwtPayload(
    [property: JsonPropertyName("iss")] string Iss,
    [property: JsonPropertyName("aud")] string Aud,
    [property: JsonPropertyName("sub")] string Sub,
    [property: JsonPropertyName("upn")] string Upn,
    [property: JsonPropertyName("groups")] string[] Groups,
    [property: JsonPropertyName("tid")] string Tid,
    [property: JsonPropertyName("mid")] string Mid,
    [property: JsonPropertyName("sid")] string Sid,
    [property: JsonPropertyName("jti")] string Jti,
    [property: JsonPropertyName("iat")] long Iat,
    [property: JsonPropertyName("nbf")] long Nbf,
    [property: JsonPropertyName("exp")] long Exp);

public sealed record JwtHeader(
    [property: JsonPropertyName("alg")] string Alg,
    [property: JsonPropertyName("typ")] string Typ);

public sealed record JwtClaims(
    Guid UserId,
    string Email,
    string CompanyId,
    Guid? MembershipId,
    Guid? SessionId,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Zero-reflection RS256 JWT issuer and validator built purely on System.Security.Cryptography.RSA
/// and source-generated System.Text.Json, with bounded verified-token caching matching Go's core.JWT.
/// </summary>
public sealed class JwtService : IDisposable
{
    private const int VerifiedCacheMax = 20_000;
    private static readonly TimeSpan Leeway = TimeSpan.FromSeconds(60);
    private static readonly string EncodedHeader = Base64UrlEncode(
        JsonSerializer.SerializeToUtf8Bytes(new JwtHeader("RS256", "JWT"), AppJsonContext.Default.JwtHeader));

    private readonly string _issuer;
    private readonly string _audience;
    private readonly RSA _publicKey;
    private readonly RSA? _privateKey;
    private readonly ConcurrentDictionary<string, (JwtClaims Claims, DateTimeOffset CachedUntil)> _verified = new(StringComparer.Ordinal);
    private int _verifiedCount;

    public JwtService(string issuer, string audience, RSA publicKey, RSA? privateKey)
    {
        _issuer = issuer;
        _audience = audience;
        _publicKey = publicKey;
        _privateKey = privateKey;
    }

    public static JwtService FromSettings(AppSettings settings)
    {
        if (!File.Exists(settings.JwtPublicKeyLocation))
            throw new FileNotFoundException($"JWT public key not found at {settings.JwtPublicKeyLocation}");

        var pub = RSA.Create();
        pub.ImportFromPem(File.ReadAllText(settings.JwtPublicKeyLocation));

        RSA? priv = null;
        if (File.Exists(settings.JwtPrivateKeyLocation))
        {
            priv = RSA.Create();
            priv.ImportFromPem(File.ReadAllText(settings.JwtPrivateKeyLocation));
        }

        return new JwtService(settings.JwtIssuer, settings.JwtAudience, pub, priv);
    }

    /// <summary>
    /// Creates an ephemeral in-memory RSA 2048 keypair (for dev mode or unit tests).
    /// </summary>
    public static JwtService CreateEphemeral(string issuer = "https://decisao.net/issuer", string audience = "decisao-clients")
    {
        var priv = RSA.Create(2048);
        var pub = RSA.Create();
        pub.ImportRSAPublicKey(priv.ExportRSAPublicKey(), out _);
        return new JwtService(issuer, audience, pub, priv);
    }

    public string Issue(
        Guid userId,
        string email,
        string[] roles,
        string companyId,
        Guid membershipId,
        Guid sessionId,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt)
    {
        if (_privateKey is null)
            throw new InvalidOperationException("No JWT private key configured for token signing.");

        var payload = new JwtPayload(
            Iss: _issuer,
            Aud: _audience,
            Sub: userId.ToString(),
            Upn: email,
            Groups: roles ?? [],
            Tid: companyId,
            Mid: membershipId.ToString(),
            Sid: sessionId.ToString(),
            Jti: Guid.CreateVersion7().ToString(),
            Iat: issuedAt.ToUnixTimeSeconds(),
            Nbf: issuedAt.ToUnixTimeSeconds(),
            Exp: expiresAt.ToUnixTimeSeconds());

        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, AppJsonContext.Default.JwtPayload);
        var encodedPayload = Base64UrlEncode(payloadBytes);
        var signingInput = $"{EncodedHeader}.{encodedPayload}";
        var signature = _privateKey.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{signingInput}.{Base64UrlEncode(signature)}";
    }

    public (JwtClaims? Claims, string? ErrorCode) Validate(ReadOnlySpan<char> bearer)
    {
        var verified = _verified.GetAlternateLookup<ReadOnlySpan<char>>();
        var now = DateTimeOffset.UtcNow;
        if (verified.TryGetValue(bearer, out var cached))
        {
            if (now < cached.CachedUntil)
                return (cached.Claims, null);
            verified.TryRemove(bearer, out _);
        }

        var token = bearer.ToString();
        var (claims, error, cacheUntil) = VerifyCore(token, now);
        if (claims is not null && now < cacheUntil)
        {
            if (Interlocked.Increment(ref _verifiedCount) > VerifiedCacheMax)
            {
                _verified.Clear();
                Interlocked.Exchange(ref _verifiedCount, 1);
            }
            _verified[token] = (claims, cacheUntil);
        }

        return (claims, error);
    }

    private (JwtClaims? Claims, string? ErrorCode, DateTimeOffset CacheUntil) VerifyCore(string token, DateTimeOffset now)
    {
        var dot1 = token.IndexOf('.');
        if (dot1 <= 0) return (null, "token_invalid", default);
        var dot2 = token.IndexOf('.', dot1 + 1);
        if (dot2 <= dot1 + 1 || token.IndexOf('.', dot2 + 1) >= 0) return (null, "token_invalid", default);

        var headerB64 = token[..dot1];
        var payloadB64 = token[(dot1 + 1)..dot2];
        var sigB64 = token[(dot2 + 1)..];

        if (!TryBase64UrlDecode(headerB64, out var headerBytes) ||
            !TryBase64UrlDecode(payloadB64, out var payloadBytes) ||
            !TryBase64UrlDecode(sigB64, out var sigBytes))
        {
            return (null, "token_invalid", default);
        }

        JwtHeader? header;
        try
        {
            header = JsonSerializer.Deserialize(headerBytes, AppJsonContext.Default.JwtHeader);
        }
        catch
        {
            return (null, "token_invalid", default);
        }

        if (header is null || !string.Equals(header.Alg, "RS256", StringComparison.Ordinal))
            return (null, "token_invalid", default);

        var signingInput = Encoding.ASCII.GetBytes(token[..dot2]);
        if (!_publicKey.VerifyData(signingInput, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            return (null, "token_invalid", default);

        JwtPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize(payloadBytes, AppJsonContext.Default.JwtPayload);
        }
        catch
        {
            return (null, "token_invalid", default);
        }

        if (payload is null ||
            !string.Equals(payload.Iss, _issuer, StringComparison.Ordinal) ||
            !string.Equals(payload.Aud, _audience, StringComparison.Ordinal) ||
            payload.Exp <= 0)
        {
            return (null, "token_invalid", default);
        }

        var expTime = DateTimeOffset.FromUnixTimeSeconds(payload.Exp);
        var nbfTime = DateTimeOffset.FromUnixTimeSeconds(payload.Nbf);
        if (now > expTime + Leeway)
            return (null, "token_expired", default);
        if (payload.Nbf > 0 && now + Leeway < nbfTime)
            return (null, "token_invalid", default);

        if (!Guid.TryParse(payload.Sub, out var userId))
            return (null, "token_invalid", default);

        Guid? membershipId = Guid.TryParse(payload.Mid, out var mid) ? mid : null;
        Guid? sessionId = Guid.TryParse(payload.Sid, out var sid) ? sid : null;

        var claims = new JwtClaims(userId, payload.Upn ?? string.Empty, payload.Tid ?? string.Empty, membershipId, sessionId, expTime);
        return (claims, null, expTime + Leeway);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryBase64UrlDecode(string input, out byte[] bytes)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        s = (s.Length % 4) switch
        {
            2 => s + "==",
            3 => s + "=",
            0 => s,
            _ => string.Empty
        };
        if (s.Length == 0)
        {
            bytes = [];
            return false;
        }
        try
        {
            bytes = Convert.FromBase64String(s);
            return true;
        }
        catch
        {
            bytes = [];
            return false;
        }
    }

    public void Dispose()
    {
        _publicKey.Dispose();
        _privateKey?.Dispose();
    }
}
