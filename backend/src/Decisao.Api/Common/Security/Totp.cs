using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Decisao.Api.Common.Settings;

namespace Decisao.Api.Common.Security;

/// <summary>
/// TOTP (RFC 6238) of the platform accounts (docs/10 §3.1): HMAC-SHA1, 6 digits, steps of 30 s,
/// as every authenticator app reads an otpauth:// URL. A code is accepted one step before and
/// after now (the clock of a phone drifts), and never twice: the step of the last code used is
/// kept, and a code of that step or before is refused.
/// </summary>
public static class Totp
{
    private const int Period = 30;
    private const int Digits = 6;
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>A random secret of 160 bits, in base32 as the apps take it</summary>
    public static string NewSecret() => Base32(RandomNumberGenerator.GetBytes(20));

    /// <summary>The otpauth:// URL of the secret, for the QR code of the setup</summary>
    public static string Url(string issuer, string account, string secret) =>
        "otpauth://totp/" + PathEscape(issuer + ":" + account) + "?algorithm=SHA1&digits=" + Digits
        + "&issuer=" + QueryEscape(issuer) + "&period=" + Period + "&secret=" + QueryEscape(secret);

    /// <summary>The code of the secret at the step (time / 30 s)</summary>
    public static string Code(string secret, long step)
    {
        var key = FromBase32(secret.Trim().ToUpperInvariant());
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var sum = HMACSHA1.HashData(key, counter);
        var offset = sum[^1] & 0x0f;
        var value = BinaryPrimitives.ReadUInt32BigEndian(sum.AsSpan(offset, 4)) & 0x7fffffff;
        return (value % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>The step of an instant</summary>
    public static long Step(DateTime at) => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeSeconds() / Period;

    /// <summary>
    /// The step of the code when it is valid at now (one step around it) and after last, the
    /// step of the last code used; null otherwise
    /// </summary>
    public static long? Check(string secret, string code, DateTime now, long last)
    {
        code = code.Trim();
        if (code.Length != Digits)
        {
            return null;
        }
        var current = Step(now);
        foreach (var step in new[] { current, current - 1, current + 1 })
        {
            if (step <= last)
            {
                continue;
            }
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(code)))
            {
                return step;
            }
        }
        return null;
    }

    private static string Base32(byte[] data)
    {
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
        {
            text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }
        return text.ToString();
    }

    private static byte[] FromBase32(string text)
    {
        var output = new List<byte>(text.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in text.TrimEnd('='))
        {
            var index = Alphabet.IndexOf(c);
            if (index < 0)
            {
                throw new FormatException("TOTP secret: not base32");
            }
            buffer = (buffer << 5) | index;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return [.. output];
    }

    /// <summary>Go's url.PathEscape: a path segment keeps $&amp;+:=@</summary>
    private static string PathEscape(string s) => Escape(s, c => "$&+:=@".Contains(c), space: "%20");

    /// <summary>Go's url.QueryEscape: a space is +</summary>
    private static string QueryEscape(string s) => Escape(s, _ => false, space: "+");

    private static string Escape(string s, Func<char, bool> keep, string space)
    {
        var text = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~' || b < 128 && keep(c))
            {
                text.Append(c);
            }
            else if (c == ' ')
            {
                text.Append(space);
            }
            else
            {
                text.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return text.ToString();
    }
}

/// <summary>
/// Keeps the TOTP secrets encrypted in the database (AES-256-GCM, base64 of the nonce, the
/// ciphertext and the tag, as the Go API): a copy of the database alone does not give the
/// second factor. The key is PLATFORM_TOTP_KEY (32 bytes in base64) or, without it, derived
/// from the JWT private key.
/// </summary>
public sealed class Sealer
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[]? key;

    public Sealer(AppSettings settings)
    {
        if (settings.PlatformTotpKey.Length > 0)
        {
            byte[] decoded;
            try
            {
                decoded = Convert.FromBase64String(settings.PlatformTotpKey);
            }
            catch (FormatException)
            {
                decoded = [];
            }
            key = decoded.Length == 32
                ? decoded
                : throw new InvalidOperationException("PLATFORM_TOTP_KEY must be 32 bytes in base64 (openssl rand -base64 32)");
        }
        else if (File.Exists(settings.JwtPrivateKeyLocation))
        {
            key = SHA256.HashData([.. "decisao/platform-totp/"u8, .. File.ReadAllBytes(settings.JwtPrivateKeyLocation)]);
        }
        // Else a replica that only validates tokens does not sign in platform accounts either
    }

    private byte[] Key => key ?? throw new InvalidOperationException("no key for the TOTP secrets");

    public string Seal(string secret)
    {
        var plain = Encoding.UTF8.GetBytes(secret);
        var sealed_ = new byte[NonceSize + plain.Length + TagSize];
        var nonce = sealed_.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Key, TagSize);
        aes.Encrypt(nonce, plain, sealed_.AsSpan(NonceSize, plain.Length), sealed_.AsSpan(NonceSize + plain.Length, TagSize));
        return Convert.ToBase64String(sealed_);
    }

    public string Open(string sealedText)
    {
        var raw = Convert.FromBase64String(sealedText);
        if (raw.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("sealed secret: bad text");
        }
        var plain = new byte[raw.Length - NonceSize - TagSize];
        using var aes = new AesGcm(Key, TagSize);
        aes.Decrypt(raw.AsSpan(0, NonceSize), raw.AsSpan(NonceSize, plain.Length), raw.AsSpan(NonceSize + plain.Length), plain);
        return Encoding.UTF8.GetString(plain);
    }
}
