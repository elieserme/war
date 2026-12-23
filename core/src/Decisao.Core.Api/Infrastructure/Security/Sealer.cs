using System.Security.Cryptography;
using System.Text;
using Decisao.Core.Api.Infrastructure.Configuration;

namespace Decisao.Core.Api.Infrastructure.Security;

/// <summary>
/// AES-256-GCM authenticated secret sealer (for A1 PFX certificates, passwords, CSC tokens, TOTP secrets).
/// </summary>
public sealed class SecretSealer
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] _key;

    public SecretSealer(byte[] key)
    {
        if (key.Length != 32)
            throw new ArgumentException("AES-256 key must be 32 bytes.", nameof(key));
        _key = key;
    }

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

    public string SealString(string plaintext) =>
        Convert.ToBase64String(SealBytes(Encoding.UTF8.GetBytes(plaintext)));

    public string UnsealString(string sealedBase64) =>
        Encoding.UTF8.GetString(UnsealBytes(Convert.FromBase64String(sealedBase64)));

    public byte[] SealBytes(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData = default)
    {
        var output = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = output.AsSpan(0, NonceSize);
        var tag = output.AsSpan(NonceSize, TagSize);
        var cipher = output.AsSpan(NonceSize + TagSize);

        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plaintext, cipher, tag, associatedData);
        return output;
    }

    public byte[] UnsealBytes(ReadOnlySpan<byte> sealedData, ReadOnlySpan<byte> associatedData = default)
    {
        if (sealedData.Length < NonceSize + TagSize)
            throw new CryptographicException("Invalid sealed payload length.");

        var nonce = sealedData[..NonceSize];
        var tag = sealedData.Slice(NonceSize, TagSize);
        var cipher = sealedData[(NonceSize + TagSize)..];
        var plaintext = new byte[cipher.Length];

        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plaintext, associatedData);
        return plaintext;
    }
}
