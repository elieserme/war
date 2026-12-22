using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Decisao.Core.Api.Infrastructure.Security;

/// <summary>
/// RFC 6238 TOTP (HMAC-SHA1, 6 digits, 30s period, ±1 step window) and recovery code generator/verifier.
/// Zero reflection, 100% Native AOT compatible.
/// </summary>
public static class TotpHelper
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public const int StepSeconds = 30;
    public const int Digits = 6;
    public const int RecoveryCodeCount = 8;

    public static string GenerateSecretBase32(int byteLength = 20)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return EncodeBase32(bytes);
    }

    public static string BuildOtpAuthUri(string issuer, string accountName, string secretBase32)
    {
        var encodedIssuer = Uri.EscapeDataString(issuer);
        var encodedAccount = Uri.EscapeDataString(accountName);
        return $"otpauth://totp/{encodedIssuer}:{encodedAccount}?secret={secretBase32}&issuer={encodedIssuer}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
    }

    public static bool VerifyCode(string secretBase32, string? code, DateTimeOffset? now = null, int skewSteps = 1)
    {
        if (string.IsNullOrWhiteSpace(code))
            return false;

        var normalized = new string(code.Where(char.IsDigit).ToArray());
        if (normalized.Length != Digits)
            return false;

        if (!TryDecodeBase32(secretBase32, out var key) || key.Length == 0)
            return false;

        var unixSeconds = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var currentStep = unixSeconds / StepSeconds;
        var expectedBytes = Encoding.ASCII.GetBytes(normalized);

        for (var offset = -skewSteps; offset <= skewSteps; offset++)
        {
            var candidate = ComputeTotp(key, currentStep + offset);
            var candidateBytes = Encoding.ASCII.GetBytes(candidate);
            if (CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes))
                return true;
        }

        return false;
    }

    public static string ComputeTotp(byte[] secretKey, long counter)
    {
        Span<byte> counterBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, counter);

        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(secretKey, counterBytes, hash);

        var offset = hash[19] & 0x0F;
        var binaryCode =
            ((hash[offset] & 0x7F) << 24) |
            ((hash[offset + 1] & 0xFF) << 16) |
            ((hash[offset + 2] & 0xFF) << 8) |
            (hash[offset + 3] & 0xFF);

        var otp = binaryCode % 1_000_000;
        return otp.ToString("D6", CultureInfo.InvariantCulture);
    }

    public static (string[] PlainCodes, string[] HashedCodes) GenerateRecoveryCodes(int count = RecoveryCodeCount)
    {
        var plain = new string[count];
        var hashed = new string[count];
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        Span<char> codeChars = stackalloc char[9];
        for (var i = 0; i < count; i++)
        {
            var raw = RandomNumberGenerator.GetBytes(8);
            for (var j = 0; j < 4; j++) codeChars[j] = chars[raw[j] % chars.Length];
            codeChars[4] = '-';
            for (var j = 0; j < 4; j++) codeChars[5 + j] = chars[raw[4 + j] % chars.Length];
            var c = new string(codeChars);
            plain[i] = c;
            hashed[i] = HashRecoveryCode(c);
        }

        return (plain, hashed);
    }

    public static string HashRecoveryCode(string code)
    {
        var normalized = NormalizeRecoveryCode(code);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    public static string NormalizeRecoveryCode(string code) =>
        new string(code.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static string EncodeBase32(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return string.Empty;
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = data[0], next = 1, bitsLeft = 8;
        while (bitsLeft > 0 || next < data.Length)
        {
            if (bitsLeft < 5)
            {
                if (next < data.Length)
                {
                    buffer = (buffer << 8) | data[next++];
                    bitsLeft += 8;
                }
                else
                {
                    var pad = 5 - bitsLeft;
                    buffer <<= pad;
                    bitsLeft += pad;
                }
            }
            var idx = (buffer >> (bitsLeft - 5)) & 0x1F;
            bitsLeft -= 5;
            sb.Append(Base32Alphabet[idx]);
        }
        return sb.ToString();
    }

    public static bool TryDecodeBase32(string base32, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(base32)) return false;

        var cleaned = base32.Trim().TrimEnd('=').Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        var output = new List<byte>((cleaned.Length * 5) / 8);
        int buffer = 0, bitsLeft = 0;

        foreach (var ch in cleaned)
        {
            var val = Base32Alphabet.IndexOf(ch);
            if (val < 0) return false;
            buffer = (buffer << 5) | val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                output.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }

        bytes = [.. output];
        return true;
    }
}
