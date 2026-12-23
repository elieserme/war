using System.Security.Cryptography;
using Decisao.Core.Api.Infrastructure.Configuration;

namespace Decisao.Core.Api.Infrastructure.Security;

public sealed partial class SecretSealer
{
    public static SecretSealer FromSettings(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.PlatformTotpKey))
        {
            var decoded = Convert.FromBase64String(settings.PlatformTotpKey);
            if (decoded.Length != 32)
                throw new InvalidOperationException("PLATFORM_TOTP_KEY must decode to 32 bytes.");
            return new SecretSealer(decoded);
        }

        if (File.Exists(settings.JwtPrivateKeyLocation))
        {
            var derived = SHA256.HashData(File.ReadAllBytes(settings.JwtPrivateKeyLocation));
            return new SecretSealer(derived);
        }

        return new SecretSealer(RandomNumberGenerator.GetBytes(32));
    }
}
