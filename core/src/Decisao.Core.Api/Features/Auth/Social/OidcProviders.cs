using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private sealed record SocialIdentity(string Provider, string Subject, string Email, bool EmailVerified);

    private static partial class SocialOidcVerifier
    {
        private static readonly string[] KnownProviders = ["google", "apple"];
        private static readonly ConcurrentDictionary<string, JwksCacheEntry> JwksCache = new(StringComparer.Ordinal);

        private sealed class JwksCacheEntry
        {
            public SemaphoreSlim Gate { get; } = new(1, 1);
            public Dictionary<string, RSAParameters> Keys { get; set; } = new(StringComparer.Ordinal);
            public DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.MinValue;
            public DateTimeOffset AttemptedAt { get; set; } = DateTimeOffset.MinValue;
        }

        public static bool IsKnownProvider(string? provider) =>
            provider is "google" or "apple";

        public static int ProviderOrder(string provider) => provider switch
        {
            "google" => 0,
            "apple" => 1,
            _ => 99
        };

        public static string DisplayName(string provider) => provider switch
        {
            "google" => "Google",
            "apple" => "Apple",
            _ => provider
        };

        public static string[] EnabledProviders(AppSettings settings) =>
            KnownProviders.Where(p => ClientIdsFor(settings, p).Length > 0).ToArray();

        private static string[] ClientIdsFor(AppSettings settings, string provider)
        {
            var list = new List<string>();
            void AddCsv(string? raw)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (part.Length > 0 && !list.Contains(part, StringComparer.Ordinal))
                        list.Add(part);
                }
            }

            if (provider == "google")
            {
                foreach (var id in settings.GoogleClientIds)
                    AddCsv(id);
            }
            else if (provider == "apple")
            {
                foreach (var id in settings.AppleClientIds)
                    AddCsv(id);
            }

            return [.. list];
        }

        private static string JwksUrlFor(AppSettings settings, string provider) => provider switch
        {
            "google" => settings.GoogleJwksUrl,
            "apple" => settings.AppleJwksUrl,
            _ => string.Empty
        };

        private static string[] ValidIssuersFor(string provider) => provider switch
        {
            "google" => ["https://accounts.google.com", "accounts.google.com"],
            "apple" => ["https://appleid.apple.com"],
            _ => []
        };

        private static async Task<RSAParameters?> ResolveKeyAsync(
            IHttpClientFactory httpClientFactory,
            string jwksUrl,
            string kid,
            CancellationToken ct)
        {
            var entry = JwksCache.GetOrAdd(jwksUrl, _ => new JwksCacheEntry());
            await entry.Gate.WaitAsync(ct);
            try
            {
                var now = DateTimeOffset.UtcNow;
                if (entry.Keys.TryGetValue(kid, out var cached) && now - entry.FetchedAt < TimeSpan.FromHours(1))
                    return cached;

                if (now - entry.AttemptedAt >= TimeSpan.FromMinutes(1) || now - entry.FetchedAt >= TimeSpan.FromHours(1))
                {
                    entry.AttemptedAt = now;
                    try
                    {
                        var http = httpClientFactory.CreateClient("ExternalLookups");
                        var json = await http.GetStringAsync(jwksUrl, ct);
                        var doc = JsonNode.Parse(json) as JsonObject;
                        if (doc?["keys"] is JsonArray keysArr)
                        {
                            var map = new Dictionary<string, RSAParameters>(StringComparer.Ordinal);
                            foreach (var node in keysArr)
                            {
                                if (node is not JsonObject kObj) continue;
                                if (!string.Equals(AuthParitySupport.GetOptionalString(kObj, "kty"), "RSA", StringComparison.Ordinal))
                                    continue;
                                var id = AuthParitySupport.GetOptionalString(kObj, "kid");
                                var n = AuthParitySupport.GetOptionalString(kObj, "n");
                                var e = AuthParitySupport.GetOptionalString(kObj, "e");
                                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(n) || string.IsNullOrEmpty(e))
                                    continue;
                                if (SpecialJwtHelper.TryBase64UrlDecode(n, out var mod) &&
                                    SpecialJwtHelper.TryBase64UrlDecode(e, out var exp))
                                {
                                    map.TryAdd(id, new RSAParameters { Modulus = mod, Exponent = exp });
                                }
                            }
                            entry.Keys = map;
                            entry.FetchedAt = now;
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or FormatException)
                    {
                        // Keep any previously cached keys
                    }
                }

                return entry.Keys.TryGetValue(kid, out var found) ? found : null;
            }
            finally
            {
                entry.Gate.Release();
            }
        }
    }
}
