using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Decisao.Api.Common.Settings;
using Konscious.Security.Cryptography;

namespace Decisao.Api.Common.Security;

/// <summary>
/// The passwords (docs/02-api.md §5.2): Argon2id with m=19456 KiB, t=2, p=1, a random salt, as
/// a PHC string in the format of the earlier APIs (the stored passwords keep working); BCrypt
/// hashes ($2…) are still accepted. At most PASSWORD_HASH_MAX_CONCURRENT hashes run at once,
/// so a burst of signins waits instead of taking the memory of the container.
/// </summary>
public sealed class Passwords(AppSettings settings)
{
    private const int MemoryKiB = 19456;
    private const int Iterations = 2;
    private const int Parallelism = 1;
    private const string PhcPrefix = "$argon2id$v=19$m=19456,t=2,p=1$";

    private readonly SemaphoreSlim permits = new(settings.PasswordHashMaxConcurrent);
    private readonly Lazy<string> dummy = new(() => HashPassword("dummy-password-0"));

    public Task<string> Hash(string password) => Limited(() => HashPassword(password));

    public Task<bool> Matches(string password, string hash) => Limited(() => PasswordMatches(password, hash));

    /// <summary>The work of a match without a user, so an unknown e-mail costs the same time</summary>
    public Task MatchDummy(string password) => Matches(password, dummy.Value);

    private async Task<T> Limited<T>(Func<T> work)
    {
        await permits.WaitAsync();
        try
        {
            return await Task.Run(work);
        }
        finally
        {
            permits.Release();
        }
    }

    public static bool NeedsRehash(string hash) => !hash.StartsWith(PhcPrefix, StringComparison.Ordinal);

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Argon(password, salt, Iterations, MemoryKiB, Parallelism, 32);
        return PhcPrefix + B64(salt) + "$" + B64(hash);
    }

    public static bool PasswordMatches(string password, string hash)
    {
        if (hash.StartsWith("$2", StringComparison.Ordinal))
        {
            try
            {
                return BCrypt.Net.BCrypt.Verify(password, hash);
            }
            catch (BCrypt.Net.SaltParseException)
            {
                return false;
            }
        }
        var parts = hash.Split('$');
        if (parts.Length != 6 || parts[1] != "argon2id")
        {
            return false;
        }
        ulong memory = 0, time = 0, threads = 0;
        foreach (var parameter in parts[3].Split(','))
        {
            var kv = parameter.Split('=', 2);
            if (kv.Length != 2 || !ulong.TryParse(kv[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n > uint.MaxValue)
            {
                return false;
            }
            switch (kv[0])
            {
                case "m": memory = n; break;
                case "t": time = n; break;
                case "p": threads = n; break;
                default: return false;
            }
        }
        if (FromB64(parts[4]) is not { } salt || FromB64(parts[5]) is not { } expected
            || memory == 0 || time == 0 || threads == 0 || threads > 255)
        {
            return false;
        }
        var actual = Argon(password, salt, (int)time, (int)memory, (int)threads, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static byte[] Argon(string password, byte[] salt, int iterations, int memory, int threads, int length)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            Iterations = iterations,
            MemorySize = memory,
            DegreeOfParallelism = threads,
        };
        return argon.GetBytes(length);
    }

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[]? FromB64(string text)
    {
        text = text.TrimEnd('=');
        var padded = text + new string('=', (4 - text.Length % 4) % 4);
        try
        {
            return Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The rules of a password: 8 to 128 characters, a letter and a number, not the e-mail</summary>
    public static List<string> PolicyErrors(string? password, string email)
    {
        var errors = new List<string>();
        var length = password is null ? 0 : new StringInfo(password).LengthInTextElements;
        if (password is null || length < 8)
        {
            errors.Add("A senha deve ter ao menos 8 caracteres.");
        }
        else if (length > 128)
        {
            errors.Add("A senha deve ter no máximo 128 caracteres.");
        }
        if (password is not null)
        {
            var letter = password.EnumerateRunes().Any(Rune.IsLetter);
            var digit = password.EnumerateRunes().Any(Rune.IsNumber);
            if (!letter || !digit)
            {
                errors.Add("A senha deve ter ao menos uma letra e um número.");
            }
            if (email.Length > 0 && password.Trim().Equals(email.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("A senha não pode ser igual ao e-mail.");
            }
        }
        return errors;
    }
}

/// <summary>The opaque tokens (refresh, invitation, password reset): 32 random bytes, stored as their SHA-256</summary>
public static class OpaqueTokens
{
    public static string New() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
