using System.Security.Cryptography;
using System.Text;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private const int RecoveryCodeCount = 10;
    private const int RecoveryCodeLength = 10;
    private const string RecoveryCodeChars = "abcdefghjkmnpqrstuvwxyz23456789";

    // Allow clock skew on either side of the current step, but never accept a step already consumed.
    private static long? VerifyTotpWithReplayGuard(
        SecretSealer sealer,
        string? sealedSecret,
        string code,
        DateTimeOffset now,
        long lastStep)
    {
        if (string.IsNullOrWhiteSpace(sealedSecret) || string.IsNullOrWhiteSpace(code))
            return null;

        var trimmed = code.Trim();
        if (trimmed.Length != TotpHelper.Digits || !trimmed.All(char.IsAsciiDigit))
            return null;

        string plainSecret;
        try
        {
            plainSecret = sealer.UnsealString(sealedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }

        if (!TotpHelper.TryDecodeBase32(plainSecret, out var key) || key.Length == 0)
            return null;

        var current = now.ToUnixTimeSeconds() / TotpHelper.StepSeconds;
        var expectedBytes = Encoding.ASCII.GetBytes(trimmed);

        ReadOnlySpan<long> steps = [current, current - 1, current + 1];
        foreach (var step in steps)
        {
            if (step <= lastStep)
                continue;
            var candidate = TotpHelper.ComputeTotp(key, step);
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(candidate), expectedBytes))
                return step;
        }

        return null;
    }

    // The caller must persist the new step or remaining recovery codes in the same transaction as verification.
    private static (bool Ok, bool UsedRecovery, long NewLastStep, string[] RemainingRecoveryHashes) VerifyTotpOrRecoveryCode(
        SecretSealer sealer,
        FullUserRow user,
        string code,
        DateTimeOffset now)
    {
        if (IsRecoveryCodeShape(code))
        {
            var remaining = user.TotpRecoveryCodes.ToList();
            var primaryHash = HashRecoveryCode(code);
            var legacyHash = TotpHelper.HashRecoveryCode(code);

            if (remaining.Remove(primaryHash) || remaining.Remove(legacyHash))
                return (true, true, user.TotpLastStep, [.. remaining]);

            return (false, true, user.TotpLastStep, user.TotpRecoveryCodes);
        }

        var step = VerifyTotpWithReplayGuard(sealer, user.TotpSecret, code, now, user.TotpLastStep);
        return step.HasValue
            ? (true, false, step.Value, user.TotpRecoveryCodes)
            : (false, false, user.TotpLastStep, user.TotpRecoveryCodes);
    }

    private static bool IsRecoveryCodeShape(string code)
    {
        var stripped = code.Trim().Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        return stripped.Length is RecoveryCodeLength or 8;
    }

    internal static (string[] PlainCodes, string[] HashedCodes) GenerateRecoveryCodes()
    {
        var plain = new string[RecoveryCodeCount];
        var hashes = new string[RecoveryCodeCount];
        Span<char> buf = stackalloc char[RecoveryCodeLength + 1];

        for (var i = 0; i < RecoveryCodeCount; i++)
        {
            var pos = 0;
            for (var j = 0; j < RecoveryCodeLength; j++)
            {
                if (j == RecoveryCodeLength / 2)
                    buf[pos++] = '-';
                buf[pos++] = RecoveryCodeChars[RandomNumberGenerator.GetInt32(RecoveryCodeChars.Length)];
            }
            var c = new string(buf);
            plain[i] = c;
            hashes[i] = HashRecoveryCode(c);
        }

        return (plain, hashes);
    }

    internal static string HashRecoveryCode(string code)
    {
        var normalized = code.Trim().Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("decisao/recovery/" + normalized)));
    }
}
