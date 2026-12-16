using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Decisao.Core.Api.Infrastructure.Security;

/// <summary>
/// OWASP Argon2id PHC password hasher ($argon2id$v=19$m=19456,t=2,p=1$salt$hash)
/// with legacy BCrypt compatibility and concurrency limiting, matching Go's core.Passwords.
/// </summary>
public sealed class PasswordHasher : IDisposable
{
    private const int MemoryKiB = 19456;
    private const int Iterations = 2;
    private const int Parallelism = 1;
    private const int HashLength = 32;
    private const string PhcPrefix = "$argon2id$v=19$m=19456,t=2,p=1$";

    private readonly SemaphoreSlim _permits;
    private readonly Lazy<string> _dummyHash;

    public PasswordHasher(int maxConcurrent = 4)
    {
        _permits = new SemaphoreSlim(Math.Max(maxConcurrent, 1));
        _dummyHash = new Lazy<string>(() => HashPassword("dummy-password-0"));
    }

    public async Task<string> HashAsync(string password, CancellationToken ct = default)
    {
        await _permits.WaitAsync(ct);
        try
        {
            return await Task.Run(() => HashPassword(password), ct);
        }
        finally
        {
            _permits.Release();
        }
    }

    public async Task<bool> VerifyAsync(string password, string hash, CancellationToken ct = default)
    {
        await _permits.WaitAsync(ct);
        try
        {
            return await Task.Run(() => VerifyPassword(password, hash), ct);
        }
        finally
        {
            _permits.Release();
        }
    }

    public Task VerifyDummyAsync(string password, CancellationToken ct = default) =>
        VerifyAsync(password, _dummyHash.Value, ct);

    public static bool NeedsRehash(string hash) =>
        !hash.StartsWith(PhcPrefix, StringComparison.Ordinal);

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = ComputeArgon2Id(password, salt, Iterations, MemoryKiB, Parallelism, HashLength);
        return $"{PhcPrefix}{ToBase64Raw(salt)}${ToBase64Raw(hash)}";
    }

    public static bool VerifyPassword(string password, string hash)
    {
        if (string.IsNullOrEmpty(hash))
            return false;

        if (hash.StartsWith("$2", StringComparison.Ordinal))
        {
            try
            {
                return BCrypt.Net.BCrypt.Verify(password, hash);
            }
            catch
            {
                return false;
            }
        }

        var parts = hash.Split('$');
        if (parts.Length != 6 || parts[1] != "argon2id")
            return false;

        int memory = 0, iterations = 0, parallelism = 0;
        foreach (var param in parts[3].Split(','))
        {
            var eq = param.IndexOf('=');
            if (eq <= 0 || !int.TryParse(param.AsSpan(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
                return false;

            switch (param[..eq])
            {
                case "m": memory = val; break;
                case "t": iterations = val; break;
                case "p": parallelism = val; break;
                default: return false;
            }
        }

        if (memory <= 0 || iterations <= 0 || parallelism != Parallelism)
            return false;

        if (!TryFromBase64Raw(parts[4], out var salt) || salt.Length != 16 || !TryFromBase64Raw(parts[5], out var expected) || expected.Length == 0)
            return false;

        var actual = ComputeArgon2Id(password, salt, iterations, memory, parallelism, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>
    /// Password policy matching api/internal/core/security.go (02 §5.2).
    /// </summary>
    public static List<string> PolicyErrors(string? password, string email)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(password) || password.Length < 8)
            errors.Add("A senha deve ter no mínimo 8 caracteres.");
        if (password is not null && password.Length > 128)
            errors.Add("A senha deve ter no máximo 128 caracteres.");
        if (!string.IsNullOrEmpty(password))
        {
            var hasLetter = password.Any(char.IsLetter);
            var hasDigit = password.Any(char.IsDigit);
            if (!hasLetter || !hasDigit)
                errors.Add("A senha deve conter letras e números.");

            if (!string.IsNullOrWhiteSpace(email))
            {
                var localPart = email.Split('@')[0];
                if (localPart.Length >= 4 && password.Contains(localPart, StringComparison.OrdinalIgnoreCase))
                    errors.Add("A senha não deve conter o e-mail.");
            }
        }
        return errors;
    }

    public static string GenerateOpaqueToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    public static string HashOpaqueToken(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static byte[] ComputeArgon2Id(string password, byte[] salt, int iterations, int memoryKiB, int parallelism, int length)
    {
        if (parallelism != Parallelism)
            throw new InvalidOperationException("argon2id: parallelism must be 1");

        NativeSodium.EnsureInitialized();
        var output = new byte[length];
        var pwd = Encoding.UTF8.GetBytes(password);
        if (NativeSodium.CryptoPwHash(output, (ulong)length, pwd, (ulong)pwd.Length, salt,
                (ulong)iterations, (nuint)memoryKiB * 1024, NativeSodium.Argon2id13) != 0)
        {
            throw new InvalidOperationException("libsodium crypto_pwhash failed");
        }
        return output;
    }

    private static string ToBase64Raw(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=');

    private static bool TryFromBase64Raw(string raw, out byte[] bytes)
    {
        var padded = (raw.Length % 4) switch
        {
            2 => raw + "==",
            3 => raw + "=",
            _ => raw
        };
        try
        {
            bytes = Convert.FromBase64String(padded);
            return true;
        }
        catch
        {
            bytes = [];
            return false;
        }
    }

    public void Dispose() => _permits.Dispose();
}

internal static partial class NativeSodium
{
    public const int Argon2id13 = 2;
    private static int _initialized;

    public static void EnsureInitialized()
    {
        if (Interlocked.CompareExchange(ref _initialized, 1, 0) == 0)
        {
            if (sodium_init() < 0)
            {
                Volatile.Write(ref _initialized, 0);
                throw new InvalidOperationException("libsodium: sodium_init failed");
            }
        }
    }

    [LibraryImport("libsodium")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial int sodium_init();

    [LibraryImport("libsodium")]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial int crypto_pwhash(
        byte[] output, ulong outputLength,
        byte[] password, ulong passwordLength,
        byte[] salt, ulong opsLimit, nuint memLimit, int alg);

    public static int CryptoPwHash(
        byte[] output, ulong outputLength,
        byte[] password, ulong passwordLength,
        byte[] salt, ulong opsLimit, nuint memLimit, int alg) =>
        crypto_pwhash(output, outputLength, password, passwordLength, salt, opsLimit, memLimit, alg);
}
