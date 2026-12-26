using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static partial class SocialOidcVerifier
    {
        public static async Task<SocialIdentity> VerifyAsync(
            AppSettings settings,
            IHttpClientFactory httpClientFactory,
            string provider,
            string idToken,
            string? nonce,
            CancellationToken ct)
        {
            if (!IsKnownProvider(provider))
                throw ProblemException.Invalid("provider", "Use google ou apple.");

            var clientIds = ClientIdsFor(settings, provider);
            if (clientIds.Length == 0)
            {
                throw new ProblemException(
                    StatusCodes.Status503ServiceUnavailable,
                    "social_login_unavailable",
                    "Indisponível",
                    $"O login com {DisplayName(provider)} não está disponível.");
            }

            var verified = await VerifyTokenCoreAsync(settings, httpClientFactory, provider, clientIds, idToken, nonce, ct);
            if (verified is null)
            {
                throw ProblemException.Unauthorized(
                    "invalid_social_token",
                    $"Não foi possível confirmar a sua conta {DisplayName(provider)}. Tente de novo.");
            }

            return verified;
        }

        private static async Task<SocialIdentity?> VerifyTokenCoreAsync(
            AppSettings settings,
            IHttpClientFactory httpClientFactory,
            string provider,
            string[] clientIds,
            string token,
            string? nonce,
            CancellationToken ct)
        {
            var dot1 = token.IndexOf('.');
            if (dot1 <= 0) return null;
            var dot2 = token.IndexOf('.', dot1 + 1);
            if (dot2 <= dot1 + 1 || token.IndexOf('.', dot2 + 1) >= 0) return null;

            if (!SpecialJwtHelper.TryBase64UrlDecode(token[..dot1], out var headerBytes) ||
                !SpecialJwtHelper.TryBase64UrlDecode(token[(dot1 + 1)..dot2], out var payloadBytes) ||
                !SpecialJwtHelper.TryBase64UrlDecode(token[(dot2 + 1)..], out var sigBytes))
            {
                return null;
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
                return null;
            }

            if (header is null || payload is null)
                return null;

            if (!string.Equals(AuthParitySupport.GetOptionalString(header, "alg"), "RS256", StringComparison.Ordinal))
                return null;

            var kid = AuthParitySupport.GetOptionalString(header, "kid");
            if (string.IsNullOrEmpty(kid))
                return null;

            var rsaParams = await ResolveKeyAsync(httpClientFactory, JwksUrlFor(settings, provider), kid, ct);
            if (!rsaParams.HasValue)
                return null;

            using (var rsa = RSA.Create())
            {
                rsa.ImportParameters(rsaParams.Value);
                if (!rsa.VerifyData(Encoding.ASCII.GetBytes(token[..dot2]), sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                    return null;
            }

            var iss = AuthParitySupport.GetOptionalString(payload, "iss");
            if (iss is null || !ValidIssuersFor(provider).Contains(iss, StringComparer.Ordinal))
                return null;

            if (!MatchesAudience(payload["aud"], clientIds))
                return null;

            var exp = AuthParitySupport.GetOptionalInt64(payload, "exp");
            if (!exp.HasValue || exp.Value <= 0)
                return null;

            var now = DateTimeOffset.UtcNow;
            if (now > DateTimeOffset.FromUnixTimeSeconds(exp.Value) + TokenLeeway)
                return null;

            var nbf = AuthParitySupport.GetOptionalInt64(payload, "nbf");
            if (nbf.HasValue && nbf.Value > 0 && now + TokenLeeway < DateTimeOffset.FromUnixTimeSeconds(nbf.Value))
                return null;

            if (!string.IsNullOrEmpty(nonce))
            {
                var tokenNonce = AuthParitySupport.GetOptionalString(payload, "nonce");
                var hashedNonce = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(nonce)));
                if (string.IsNullOrEmpty(tokenNonce) || (tokenNonce != nonce && tokenNonce != hashedNonce))
                    return null;
            }

            var sub = AuthParitySupport.GetOptionalString(payload, "sub");
            if (string.IsNullOrEmpty(sub) || sub.Length > 255)
                return null;

            var rawEmail = AuthParitySupport.GetOptionalString(payload, "email");
            var email = string.IsNullOrWhiteSpace(rawEmail) ? string.Empty : DocumentValidator.NormalizeEmail(rawEmail);

            var emailVerified = false;
            if (payload["email_verified"] is JsonValue ev)
            {
                if (ev.TryGetValue<bool>(out var b))
                    emailVerified = b;
                else if (ev.TryGetValue<string>(out var s))
                    emailVerified = string.Equals(s, "true", StringComparison.Ordinal);
            }

            if (email.Length is 0 or > 255)
            {
                email = string.Empty;
                emailVerified = false;
            }

            return new SocialIdentity(provider, sub, email, emailVerified);
        }

        private static bool MatchesAudience(JsonNode? audNode, string[] allowedClientIds)
        {
            if (audNode is JsonValue v && v.TryGetValue<string>(out var single))
                return allowedClientIds.Contains(single, StringComparer.Ordinal);

            if (audNode is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    if (item is JsonValue av && av.TryGetValue<string>(out var s) && allowedClientIds.Contains(s, StringComparer.Ordinal))
                        return true;
                }
            }

            return false;
        }
    }
}
