using System.Security.Cryptography;

namespace Decisao.Desktop.Core.Sync;

/// <summary>
/// UUID version 7 (RFC 9562), the ids the app gives to what it creates offline (docs/12 §3.4): the
/// 48-bit Unix time in milliseconds, then 12 bits that count up inside the same millisecond (so the
/// ids made by this app sort in the order they were made) and 62 random bits. The API takes only v7
/// ids (02 §8.2).
/// </summary>
public static class UuidV7
{
    static readonly Lock Gate = new();
    static long lastMs = -1;
    static int lastCounter;

    /// <summary>A new UUIDv7, in the canonical lowercase form (8-4-4-4-12).</summary>
    public static string New()
    {
        long ms;
        int counter;
        lock (Gate)
        {
            ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (ms <= lastMs)
            {
                // The same millisecond (or the clock went back): the next count, and past 4095 the next ms
                ms = lastMs;
                counter = lastCounter + 1;
                if (counter > 0xFFF)
                {
                    ms++;
                    counter = 0;
                }
            }
            else
            {
                Span<byte> two = stackalloc byte[2];
                RandomNumberGenerator.Fill(two);
                counter = ((two[0] << 8) | two[1]) & 0x7FF; // room to count up inside the millisecond
            }
            lastMs = ms;
            lastCounter = counter;
        }
        return ToText(Bytes(ms, counter));
    }

    /// <summary>The bytes of a v7 for a given time in ms; counter is the 12 bits after the time.</summary>
    public static byte[] Bytes(long unixMs, int counter)
    {
        var b = new byte[16];
        RandomNumberGenerator.Fill(b);
        for (var i = 0; i < 6; i++)
            b[i] = (byte)(unixMs >> (8 * (5 - i)));
        b[6] = (byte)(0x70 | ((counter >> 8) & 0x0F));
        b[7] = (byte)counter;
        b[8] = (byte)(0x80 | (b[8] & 0x3F));
        return b;
    }

    public static string ToText(byte[] b)
    {
        var hex = Convert.ToHexStringLower(b);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    /// <summary>True for the canonical form of a version 7, variant 10 UUID.</summary>
    public static bool IsV7(string? s)
    {
        if (s is null || s.Length != 36)
            return false;
        for (var i = 0; i < 36; i++)
        {
            if (i is 8 or 13 or 18 or 23)
            {
                if (s[i] != '-')
                    return false;
            }
            else if (!(char.IsAsciiDigit(s[i]) || s[i] is >= 'a' and <= 'f'))
                return false;
        }
        return s[14] == '7' && s[19] is '8' or '9' or 'a' or 'b';
    }

    /// <summary>The Unix time in ms of a v7 id.</summary>
    public static long TimeOf(string s) => Convert.ToInt64(s[..8] + s[9..13], 16);
}
