using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Decisao.Api.Core;

/// <summary>
/// Access tokens (02 §5.1): RS256 JWTs with the user (sub, upn), the company (tid), the
/// membership (mid), the session (sid) and the roles (groups)
/// </summary>
public sealed class Jwt
{
    private readonly Settings settings;
    private readonly RsaSecurityKey publicKey;
    private readonly SigningCredentials? signing;
    private readonly JsonWebTokenHandler handler = new() { MapInboundClaims = false };

    public Jwt(Settings settings)
    {
        this.settings = settings;
        var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(settings.JwtPublicKeyLocation));
        publicKey = new RsaSecurityKey(rsa);
        if (File.Exists(settings.JwtPrivateKeyLocation))
        {
            var privateRsa = RSA.Create();
            privateRsa.ImportFromPem(File.ReadAllText(settings.JwtPrivateKeyLocation));
            signing = new SigningCredentials(new RsaSecurityKey(privateRsa), SecurityAlgorithms.RsaSha256);
        }
    }

    public string Issue(Guid userId, string email, IEnumerable<string> roles, string companyId, Guid membershipId,
        Guid sessionId, DateTimeOffset issuedAt, DateTimeOffset expiresAt)
    {
        var claims = new Dictionary<string, object>
        {
            ["upn"] = email,
            ["groups"] = roles.ToArray(),
            ["tid"] = companyId,
            ["mid"] = membershipId.ToString(),
            ["sid"] = sessionId.ToString(),
            ["jti"] = Ids.New().ToString(),
        };
        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = settings.JwtIssuer,
            Audience = settings.JwtAudience,
            Subject = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", userId.ToString())]),
            Claims = claims,
            IssuedAt = issuedAt.UtcDateTime,
            NotBefore = issuedAt.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = signing ?? throw new InvalidOperationException("No JWT private key"),
        });
    }

    public sealed record Claims(Guid UserId, string? Email, string? CompanyId, Guid? MembershipId, Guid? SessionId);

    /// <summary>The claims of a valid token, or the code of the failure (token_expired, token_invalid)</summary>
    public async Task<(Claims? Claims, string? Error)> Validate(string token)
    {
        var result = await handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = settings.JwtIssuer,
            ValidAudience = settings.JwtAudience,
            IssuerSigningKey = publicKey,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.FromSeconds(60),
        });
        if (!result.IsValid)
        {
            return (null, result.Exception is SecurityTokenExpiredException ? "token_expired" : "token_invalid");
        }
        string? Text(string name) => result.Claims.TryGetValue(name, out var value) ? value?.ToString() : null;
        Guid? Id(string name) => Guid.TryParse(Text(name), out var id) ? id : null;
        if (Id("sub") is not { } userId)
        {
            return (null, "token_invalid");
        }
        return (new Claims(userId, Text("upn"), Text("tid"), Id("mid"), Id("sid")), null);
    }
}

/// <summary>Reads the bearer token of the request into Current; a bad token is refused when a check needs it</summary>
public sealed class Authentication(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, Jwt jwt, Current current)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var (claims, error) = await jwt.Validate(header[7..].Trim());
            if (claims is not null)
            {
                current.SignIn(claims.UserId, claims.Email, claims.CompanyId, claims.MembershipId, claims.SessionId);
            }
            else
            {
                current.TokenError = error;
            }
        }
        await next(context);
    }
}

/// <summary>
/// Argon2id password hashes (02 §5.2) as PHC strings, with the OWASP parameters:
/// $argon2id$v=19$m=19456,t=2,p=1$salt$hash. Bcrypt hashes of the first model are still
/// accepted, and NeedsRehash tells signin to replace them.
/// </summary>
public sealed class Passwords
{
    private const int MemoryKib = 19456;
    private const int Iterations = 2;
    private const int Parallelism = 1;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private static readonly string Prefix = $"$argon2id$v=19$m={MemoryKib},t={Iterations},p={Parallelism}$";

    // Compared against when the e-mail does not exist, so both cases take the same time
    private string? dummy;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return Prefix + B64(salt) + "$" + B64(Argon2(password, salt, MemoryKib, Iterations, Parallelism));
    }

    public bool Matches(string? password, string? hash)
    {
        if (password is null || hash is null)
        {
            return false;
        }
        if (hash.StartsWith("$2"))
        {
            try
            {
                return BCrypt.Net.BCrypt.Verify(password, hash);
            }
            catch (BCrypt.Net.SaltParseException)
            {
                return false;
            }
        }
        var parts = hash.Split('$');
        if (parts.Length != 6 || parts[1] != "argon2id")
        {
            return false;
        }
        int memory = 0, iterations = 0, parallelism = 0;
        foreach (var parameter in parts[3].Split(','))
        {
            var pair = parameter.Split('=', 2);
            var value = int.Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture);
            switch (pair[0])
            {
                case "m": memory = value; break;
                case "t": iterations = value; break;
                case "p": parallelism = value; break;
                default: return false;
            }
        }
        var expected = Unb64(parts[5]);
        var actual = Argon2(password, Unb64(parts[4]), memory, iterations, parallelism);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public bool NeedsRehash(string hash) => !hash.StartsWith(Prefix, StringComparison.Ordinal);

    public void MatchDummy(string? password)
    {
        dummy ??= Hash("dummy-password-0");
        Matches(password, dummy);
    }

    // Password policy (02 §5.2); empty when the password is acceptable
    public List<string> PolicyErrors(string? password, string? email)
    {
        var errors = new List<string>();
        if (password is null || password.Length < 8)
        {
            errors.Add("A senha deve ter ao menos 8 caracteres.");
        }
        else if (password.Length > 128)
        {
            errors.Add("A senha deve ter no máximo 128 caracteres.");
        }
        if (password is not null && (!password.Any(char.IsLetter) || !password.Any(char.IsDigit)))
        {
            errors.Add("A senha deve ter ao menos uma letra e um número.");
        }
        if (password is not null && email is not null
                && password.Trim().ToLowerInvariant() == email.Trim().ToLowerInvariant())
        {
            errors.Add("A senha não pode ser igual ao e-mail.");
        }
        return errors;
    }

    private static byte[] Argon2(string password, byte[] salt, int memory, int iterations, int parallelism)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memory,
            Iterations = iterations,
            DegreeOfParallelism = parallelism,
        };
        return argon.GetBytes(HashBytes);
    }

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] Unb64(string text) => Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
}

/// <summary>
/// Opaque tokens (refresh, invitation, password reset): 32 random bytes in base64url for
/// the client, and only their SHA-256 in the database (02 §5.1)
/// </summary>
public static class OpaqueTokens
{
    public static string Generate() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
