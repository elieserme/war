using System.Collections.Concurrent;
using System.Security.Cryptography;
using Decisao.Api.Common.Settings;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Decisao.Api.Common.Security;

/// <summary>The claims of an access token the API reads</summary>
public sealed record TokenClaims(Guid UserId, string Email, string CompanyId, Guid? MembershipId, Guid? SessionId);

/// <summary>The claims of a platform token</summary>
public sealed record PlatformClaims(Guid AccountId, string Email, string Role, Guid SessionId)
{
    public const string Operator = "operator";
    public const string Partner = "partner";
}

/// <summary>
/// The access tokens: JWT RS256 with the keys of JWT_PRIVATE_KEY_LOCATION and
/// JWT_PUBLIC_KEY_LOCATION, the same claims as the Go API (docs/02-api.md §5.1). A signature is
/// checked once: the text of a valid token stays in a cache (up to 20 000 tokens) with its
/// claims until it expires.
/// </summary>
public sealed class JwtTokens
{
    private const int VerifiedMax = 20_000;
    private static readonly TimeSpan Leeway = TimeSpan.FromSeconds(60);

    private readonly JsonWebTokenHandler handler = new() { MapInboundClaims = false };
    private readonly TokenValidationParameters validation;
    private readonly SigningCredentials? signing;
    private readonly string issuer;
    private readonly string audience;
    private readonly ConcurrentDictionary<string, (TokenClaims Claims, DateTime Expires)> verified = new(StringComparer.Ordinal);

    public JwtTokens(AppSettings settings)
    {
        issuer = settings.JwtIssuer;
        audience = settings.JwtAudience;
        var publicKey = RSA.Create();
        try
        {
            publicKey.ImportFromPem(File.ReadAllText(settings.JwtPublicKeyLocation));
        }
        catch (Exception e) when (e is IOException or CryptographicException or ArgumentException)
        {
            throw new InvalidOperationException($"JWT public key {settings.JwtPublicKeyLocation}: {e.Message}", e);
        }
        validation = new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudience = audience,
            IssuerSigningKey = new RsaSecurityKey(publicKey),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = Leeway,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
        };
        if (File.Exists(settings.JwtPrivateKeyLocation))
        {
            var privateKey = RSA.Create();
            privateKey.ImportFromPem(File.ReadAllText(settings.JwtPrivateKeyLocation));
            signing = new SigningCredentials(new RsaSecurityKey(privateKey), SecurityAlgorithms.RsaSha256);
        }
    }

    public string Issue(Guid user, string email, IReadOnlyList<string> roles, string company, Guid membership,
        Guid session, DateTime issued, DateTime expires)
    {
        if (signing is null)
        {
            throw new InvalidOperationException("no JWT private key");
        }
        var descriptor = new SecurityTokenDescriptor
        {
            SigningCredentials = signing,
            Issuer = issuer,
            Audience = audience,
            IssuedAt = issued,
            NotBefore = issued,
            Expires = expires,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = user.ToString(),
                ["upn"] = email,
                ["groups"] = roles.ToArray(),
                ["tid"] = company,
                ["mid"] = membership.ToString(),
                ["sid"] = session.ToString(),
                ["jti"] = Ids.New().ToString(),
            },
        };
        return handler.CreateToken(descriptor);
    }

    // The platform (docs/10 §3.1): the tokens of the accounts of who runs the SaaS are signed
    // with the same keys but for another audience ({JWT_AUDIENCE}/platform), so a token of a
    // company never opens a route of the platform, nor the other way round. Between the
    // password and the TOTP code, a challenge of 5 minutes ({JWT_AUDIENCE}/platform-mfa)
    // carries the account.

    private string PlatformAudience(bool mfa) => audience + (mfa ? "/platform-mfa" : "/platform");

    /// <summary>
    /// Signs the access token of a platform session, or (mfa) the challenge of the second
    /// factor, whose session is the setup or check it is for
    /// </summary>
    public string IssuePlatform(Guid account, string email, string role, Guid session, bool mfa, DateTime issued, DateTime expires)
    {
        if (signing is null)
        {
            throw new InvalidOperationException("no JWT private key");
        }
        return handler.CreateToken(new SecurityTokenDescriptor
        {
            SigningCredentials = signing,
            Issuer = issuer,
            Audience = PlatformAudience(mfa),
            IssuedAt = issued,
            NotBefore = issued,
            Expires = expires,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = account.ToString(),
                ["upn"] = email,
                ["role"] = role,
                ["sid"] = session.ToString(),
                ["jti"] = Ids.New().ToString(),
            },
        });
    }

    /// <summary>The claims of a valid platform token (or challenge), or the code of why it is not</summary>
    public async Task<(PlatformClaims? Claims, string Code)> ValidatePlatform(string text, bool mfa)
    {
        var parameters = validation.Clone();
        parameters.ValidAudience = PlatformAudience(mfa);
        var result = await handler.ValidateTokenAsync(text, parameters);
        if (!result.IsValid)
        {
            return (null, result.Exception is SecurityTokenExpiredException ? "token_expired" : "token_invalid");
        }
        var token = (JsonWebToken)result.SecurityToken;
        string Str(string name) => token.TryGetPayloadValue<string>(name, out var v) ? v : "";
        var role = Str("role");
        if (!Guid.TryParse(Str("sub"), out var account) || !Guid.TryParse(Str("sid"), out var session)
            || role is not (PlatformClaims.Operator or PlatformClaims.Partner))
        {
            return (null, "token_invalid");
        }
        return (new PlatformClaims(account, Str("upn"), role, session), "");
    }

    // The second factor of the users of the companies (02 §5.6): between the password and the
    // code, a challenge of MfaChallengeTtl ({JWT_AUDIENCE}/mfa) carries the user and the company
    // asked; it opens no route but POST /v1/auth/mfa/verify.

    public static readonly TimeSpan MfaChallengeTtl = TimeSpan.FromMinutes(5);

    /// <summary>Signs the challenge of the second factor of a user; tenant "" for the company the signin picks</summary>
    public (string Token, DateTime Expires) IssueMfa(Guid user, string tenant, DateTime issued)
    {
        if (signing is null)
        {
            throw new InvalidOperationException("no JWT private key");
        }
        var expires = issued + MfaChallengeTtl;
        return (handler.CreateToken(new SecurityTokenDescriptor
        {
            SigningCredentials = signing,
            Issuer = issuer,
            Audience = audience + "/mfa",
            IssuedAt = issued,
            NotBefore = issued,
            Expires = expires,
            Claims = new Dictionary<string, object> { ["sub"] = user.ToString(), ["tid"] = tenant, ["jti"] = Ids.New().ToString() },
        }), expires);
    }

    /// <summary>The user and the company asked of a valid challenge, or the code of why it is not</summary>
    public async Task<(Guid? User, string Tenant, string Code)> ValidateMfa(string text)
    {
        var parameters = validation.Clone();
        parameters.ValidAudience = audience + "/mfa";
        var result = await handler.ValidateTokenAsync(text, parameters);
        if (!result.IsValid)
        {
            return (null, "", result.Exception is SecurityTokenExpiredException ? "token_expired" : "token_invalid");
        }
        var token = (JsonWebToken)result.SecurityToken;
        return token.TryGetPayloadValue<string>("sub", out var sub) && Guid.TryParse(sub, out var user)
            ? (user, token.TryGetPayloadValue<string>("tid", out var tenant) ? tenant : "", "")
            : (null, "", "token_invalid");
    }

    // The manager's approval of a discount (04 §11.1): POST /v1/auth/verify-approval checks the
    // e-mail and password of a member with sales.discount_override and answers a token of
    // DiscountApprovalTtl ({JWT_AUDIENCE}/approval) naming the manager, the seller it was given
    // to and the company. The seller sends it as approvalToken with the sale; it opens no route.

    public static readonly TimeSpan DiscountApprovalTtl = TimeSpan.FromMinutes(5);

    /// <summary>Signs the approval of a manager for a seller</summary>
    public (string Token, DateTime Expires) IssueApproval(Guid manager, Guid seller, string tenant, DateTime issued)
    {
        if (signing is null)
        {
            throw new InvalidOperationException("no JWT private key");
        }
        var expires = issued + DiscountApprovalTtl;
        return (handler.CreateToken(new SecurityTokenDescriptor
        {
            SigningCredentials = signing,
            Issuer = issuer,
            Audience = audience + "/approval",
            IssuedAt = issued,
            NotBefore = issued,
            Expires = expires,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = manager.ToString(), ["for"] = seller.ToString(), ["tid"] = tenant, ["jti"] = Ids.New().ToString(),
            },
        }), expires);
    }

    /// <summary>Who approved, for whom, in which company, of a valid approval; or the code of why it is not</summary>
    public async Task<((Guid Manager, Guid Seller, string Tenant)? Claims, string Code)> ValidateApproval(string text)
    {
        var parameters = validation.Clone();
        parameters.ValidAudience = audience + "/approval";
        var result = await handler.ValidateTokenAsync(text, parameters);
        if (!result.IsValid)
        {
            return (null, result.Exception is SecurityTokenExpiredException ? "token_expired" : "token_invalid");
        }
        var token = (JsonWebToken)result.SecurityToken;
        string Str(string name) => token.TryGetPayloadValue<string>(name, out var v) ? v : "";
        return Guid.TryParse(Str("sub"), out var manager) && Guid.TryParse(Str("for"), out var seller) && Str("tid").Length > 0
            ? ((manager, seller, Str("tid")), "")
            : (null, "token_invalid");
    }

    /// <summary>The claims of a valid token, or the code of the failure (token_expired, token_invalid)</summary>
    public async Task<(TokenClaims? Claims, string Code)> Validate(string text)
    {
        var now = DateTime.UtcNow;
        if (verified.TryGetValue(text, out var hit))
        {
            if (now < hit.Expires)
            {
                return (hit.Claims, "");
            }
            verified.TryRemove(text, out _);
        }
        var result = await handler.ValidateTokenAsync(text, validation);
        if (!result.IsValid)
        {
            return (null, result.Exception is SecurityTokenExpiredException ? "token_expired" : "token_invalid");
        }
        var token = (JsonWebToken)result.SecurityToken;
        string Str(string name) => token.TryGetPayloadValue<string>(name, out var v) ? v : "";
        Guid? Id(string name) => Guid.TryParse(Str(name), out var id) ? id : null;
        if (Id("sub") is not { } userId)
        {
            return (null, "token_invalid");
        }
        var claims = new TokenClaims(userId, Str("upn"), Str("tid"), Id("mid"), Id("sid"));
        var expires = token.ValidTo + Leeway;
        if (now < expires)
        {
            if (verified.Count >= VerifiedMax)
            {
                verified.Clear();
            }
            verified[text] = (claims, expires);
        }
        return (claims, "");
    }
}
