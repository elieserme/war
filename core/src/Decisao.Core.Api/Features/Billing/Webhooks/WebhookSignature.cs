using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static readonly TimeSpan WebhookTolerance = TimeSpan.FromMinutes(5);

    internal static bool IsWebhookSignatureValid(string secret, string signature, string requestId, string dataId)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(signature))
            return false;

        string ts = string.Empty, v1 = string.Empty;
        foreach (var part in signature.Split(','))
        {
            var pair = part.Trim().Split('=', 2);
            var value = pair.Length > 1 ? pair[1].Trim() : string.Empty;
            if (pair[0].Equals("ts", StringComparison.Ordinal))
                ts = value;
            else if (pair[0].Equals("v1", StringComparison.Ordinal))
                v1 = value;
        }

        if (ts.Length == 0 || v1.Length == 0 ||
            !long.TryParse(ts, NumberStyles.None, CultureInfo.InvariantCulture, out var tsNum))
        {
            return false;
        }

        var tsInstant = tsNum > 1_000_000_000_000
            ? DateTimeOffset.FromUnixTimeMilliseconds(tsNum)
            : DateTimeOffset.FromUnixTimeSeconds(Math.Min(tsNum, 253_402_300_799));

        var age = DateTimeOffset.UtcNow - tsInstant;
        if (age < -WebhookTolerance || age > WebhookTolerance)
            return false;

        var manifest = new StringBuilder();
        if (dataId.Length > 0)
            manifest.Append("id:").Append(dataId.ToLowerInvariant()).Append(';');
        if (requestId.Length > 0)
            manifest.Append("request-id:").Append(requestId).Append(';');
        manifest.Append("ts:").Append(ts).Append(';');

        var expectedHex = Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest.ToString())));

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expectedHex),
            Encoding.UTF8.GetBytes(v1.ToLowerInvariant()));
    }
}
