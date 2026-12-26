using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static readonly TimeSpan TokenLeeway = TimeSpan.FromSeconds(60);

    private static class SpecialJwtHelper
    {
        private static readonly string EncodedHeader = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        private static readonly ConcurrentDictionary<string, (RSA Public, RSA? Private)> KeyCache = new(StringComparer.Ordinal);
        private static readonly Lazy<(RSA Public, RSA Private)> EphemeralKey = new(() =>
        {
            var priv = RSA.Create(2048);
            var pub = RSA.Create();
            pub.ImportRSAPublicKey(priv.ExportRSAPublicKey(), out _);
            return (pub, priv);
        });

        private static (RSA Public, RSA? Private) ResolveKeys(AppSettings settings)
        {
            var cacheKey = $"{settings.JwtPublicKeyLocation}|{settings.JwtPrivateKeyLocation}";
            if (File.Exists(settings.JwtPublicKeyLocation))
            {
                return KeyCache.GetOrAdd(cacheKey, _ =>
                {
                    var pub = RSA.Create();
                    pub.ImportFromPem(File.ReadAllText(settings.JwtPublicKeyLocation));
                    RSA? priv = null;
                    if (File.Exists(settings.JwtPrivateKeyLocation))
                    {
                        priv = RSA.Create();
                        priv.ImportFromPem(File.ReadAllText(settings.JwtPrivateKeyLocation));
                    }
                    return (pub, priv);
                });
            }

            var eph = EphemeralKey.Value;
            return (eph.Public, eph.Private);
        }

        public static JsonObject IssueMfaChallenge(AppSettings settings, Guid userId, string? tenant, DateTimeOffset issuedAt)
        {
            var expiresAt = issuedAt + MfaChallengeTtl;
            var payload = new JsonObject
            {
                ["iss"] = settings.JwtIssuer,
                ["aud"] = settings.JwtAudience + "/mfa",
                ["sub"] = userId.ToString(),
                ["tid"] = tenant ?? string.Empty,
                ["jti"] = Guid.CreateVersion7().ToString(),
                ["iat"] = issuedAt.ToUnixTimeSeconds(),
                ["nbf"] = issuedAt.ToUnixTimeSeconds(),
                ["exp"] = expiresAt.ToUnixTimeSeconds()
            };

            var token = Sign(settings, payload);
            return new JsonObject
            {
                ["mfaRequired"] = true,
                ["challenge"] = token,
                ["challengeExpiresAt"] = AuthParitySupport.FormatInstant(expiresAt)
            };
        }

        public static (Guid? UserId, string Tenant, string? ErrorCode) ValidateMfaChallenge(AppSettings settings, string token)
        {
            var (payload, errorCode) = Verify(settings, token, settings.JwtAudience + "/mfa");
            if (payload is null)
                return (null, string.Empty, errorCode);

            var sub = AuthParitySupport.GetOptionalString(payload, "sub");
            if (!Guid.TryParse(sub, out var userId))
                return (null, string.Empty, "token_invalid");

            var tenant = AuthParitySupport.GetOptionalString(payload, "tid") ?? string.Empty;
            return (userId, tenant, null);
        }

        public static (string Token, DateTimeOffset ExpiresAt) IssueApprovalToken(
            AppSettings settings, Guid managerId, Guid sellerId, string tenantId, DateTimeOffset issuedAt)
        {
            var expiresAt = issuedAt + DiscountApprovalTtl;
            var payload = new JsonObject
            {
                ["iss"] = settings.JwtIssuer,
                ["aud"] = settings.JwtAudience + "/approval",
                ["sub"] = managerId.ToString(),
                ["for"] = sellerId.ToString(),
                ["tid"] = tenantId,
                ["jti"] = Guid.CreateVersion7().ToString(),
                ["iat"] = issuedAt.ToUnixTimeSeconds(),
                ["nbf"] = issuedAt.ToUnixTimeSeconds(),
                ["exp"] = expiresAt.ToUnixTimeSeconds()
            };

            return (Sign(settings, payload), expiresAt);
        }

        public static Guid VerifyApprovalToken(AppSettings settings, string token, Guid sellerId, string tenantId)
        {
            var (payload, err) = Verify(settings, token, settings.JwtAudience + "/approval");
            if (err is not null || payload is null)
                throw ProblemException.Forbidden("approval_invalid", "Aprovação de desconto inválida ou expirada.");

            var sub = AuthParitySupport.GetOptionalString(payload, "sub");
            var forSeller = AuthParitySupport.GetOptionalString(payload, "for");
            var tid = AuthParitySupport.GetOptionalString(payload, "tid");
            if (!Guid.TryParse(sub, out var managerId) ||
                !Guid.TryParse(forSeller, out var targetSeller) ||
                targetSeller != sellerId ||
                !string.Equals(tid, tenantId, StringComparison.Ordinal))
            {
                throw ProblemException.Forbidden("approval_invalid", "Aprovação de desconto inválida ou expirada.");
            }

            return managerId;
        }

        private static string Sign(AppSettings settings, JsonObject payload)
        {
            var (_, priv) = ResolveKeys(settings);
            if (priv is null)
                throw new InvalidOperationException("No JWT private key configured for signing.");

            var payloadBytes = AuthParitySupport.SerializeToUtf8Bytes(payload);
            var signingInput = $"{EncodedHeader}.{Base64UrlEncode(payloadBytes)}";
            var sig = priv.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return $"{signingInput}.{Base64UrlEncode(sig)}";
        }

        private static (JsonObject? Payload, string? ErrorCode) Verify(AppSettings settings, string token, string expectedAudience)
        {
            var dot1 = token.IndexOf('.');
            if (dot1 <= 0) return (null, "token_invalid");
            var dot2 = token.IndexOf('.', dot1 + 1);
            if (dot2 <= dot1 + 1 || token.IndexOf('.', dot2 + 1) >= 0) return (null, "token_invalid");

            if (!TryBase64UrlDecode(token[..dot1], out var headerBytes) ||
                !TryBase64UrlDecode(token[(dot1 + 1)..dot2], out var payloadBytes) ||
                !TryBase64UrlDecode(token[(dot2 + 1)..], out var sigBytes))
            {
                return (null, "token_invalid");
            }

            JsonObject? header;
            JsonObject? payload;
            try
            {
                header = JsonNode.Parse(headerBytes) as JsonObject;
                payload = JsonNode.Parse(payloadBytes) as JsonObject;
            }
            catch (JsonException)
            {
                return (null, "token_invalid");
            }

            if (header is null || payload is null ||
                !string.Equals(AuthParitySupport.GetOptionalString(header, "alg"), "RS256", StringComparison.Ordinal))
            {
                return (null, "token_invalid");
            }

            var (pub, _) = ResolveKeys(settings);
            if (!pub.VerifyData(Encoding.ASCII.GetBytes(token[..dot2]), sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                return (null, "token_invalid");

            if (!string.Equals(AuthParitySupport.GetOptionalString(payload, "iss"), settings.JwtIssuer, StringComparison.Ordinal) ||
                !string.Equals(AuthParitySupport.GetOptionalString(payload, "aud"), expectedAudience, StringComparison.Ordinal))
            {
                return (null, "token_invalid");
            }

            var exp = AuthParitySupport.GetOptionalInt64(payload, "exp");
            if (!exp.HasValue || exp.Value <= 0)
                return (null, "token_invalid");

            var now = DateTimeOffset.UtcNow;
            var expTime = DateTimeOffset.FromUnixTimeSeconds(exp.Value);
            if (now > expTime + TokenLeeway)
                return (null, "token_expired");

            var nbf = AuthParitySupport.GetOptionalInt64(payload, "nbf");
            if (nbf.HasValue && nbf.Value > 0 && now + TokenLeeway < DateTimeOffset.FromUnixTimeSeconds(nbf.Value))
                return (null, "token_invalid");

            return (payload, null);
        }

        internal static string Base64UrlEncode(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        internal static bool TryBase64UrlDecode(string input, out byte[] bytes)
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
            catch (FormatException)
            {
                bytes = [];
                return false;
            }
        }
    }
}
