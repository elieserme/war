using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Decisao.Desktop.Core.Platform;

public sealed record UpdateInfo(string Version, string Url, string Sha256, long Size, string Notes);

/// <summary>
/// The updates of the AppImage (docs/12 §11; on Windows the Store and the App Installer update the
/// MSIX): latest.json of the latest release, signed with ECDSA P-256 (SHA-256, the signature as r||s
/// in base64 in latest.json.sig). Only a manifest signed by the key of the publisher is taken, only by
/// HTTPS, only a version greater than this one, and the file only with the size and the SHA-256 of
/// the manifest. The private key stays out of the repository (tools/release.mjs, secret
/// DESKTOP_UPDATE_KEY of the CI).
/// </summary>
public static class Updater
{
    /// <summary>The public key of the publisher (SPKI, PEM). Changing it asks every AppImage to be replaced by hand.</summary>
    public const string PublisherKey = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEgMFKne8mKB2i4F7u7B0QF13d6KL0
        6CJ1RoNCmFMFBvXZjHgXSWLMTNIeK/Ud99vS0AKAa8fgfEkAUksMqkqA1g==
        -----END PUBLIC KEY-----
        """;

    /// <summary>True when a and b are versions x.y.z and a is greater.</summary>
    public static bool IsNewer(string candidate, string current) =>
        Version.TryParse(candidate, out var a) && Version.TryParse(current, out var b) && a > b;

    public static bool Verify(byte[] manifest, string signatureBase64, string publicKeyPem)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            return key.VerifyData(manifest, Convert.FromBase64String(signatureBase64.Trim()), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The update to install, or null (none newer, no manifest, or not signed by the publisher).</summary>
    public static async Task<UpdateInfo?> CheckAsync(HttpClient http, string feed, string currentVersion, string publicKeyPem,
        CancellationToken ct = default)
    {
        if (!feed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return null;
        using var answer = await http.GetAsync(feed, ct).ConfigureAwait(false);
        if (!answer.IsSuccessStatusCode)
            return null; // no release with a manifest yet (404)
        var manifest = await answer.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var signature = await http.GetStringAsync(feed + ".sig", ct).ConfigureAwait(false);
        if (!Verify(manifest, signature, publicKeyPem))
            return null;
        var data = JsonNode.Parse(manifest);
        var info = new UpdateInfo(data.Str("version"), data.Str("url"), data.Str("sha256").ToLowerInvariant(),
            long.TryParse(data.Str("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) ? size : -1, data.Str("notes"));
        if (!info.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || info.Size <= 0 || info.Sha256.Length != 64)
            return null;
        return IsNewer(info.Version, currentVersion) ? info : null;
    }

    /// <summary>Downloads the file of the update into <paramref name="dir"/> and checks its size and SHA-256;
    /// the path of the file. A file that does not match is deleted.</summary>
    public static async Task<string> DownloadAsync(HttpClient http, UpdateInfo info, string dir, CancellationToken ct = default)
    {
        var path = Path.Combine(dir, $".decisao-{info.Version}.download");
        await using (var file = File.Create(path))
        {
            using var answer = await http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            answer.EnsureSuccessStatusCode();
            await using var body = await answer.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await body.CopyToAsync(file, ct).ConfigureAwait(false);
        }
        var bytes = new FileInfo(path).Length;
        string hash;
        await using (var file = File.OpenRead(path))
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
        if (bytes != info.Size || hash != info.Sha256)
        {
            File.Delete(path);
            throw new InvalidDataException("O arquivo baixado não confere com o manifesto da atualização.");
        }
        return path;
    }

    /// <summary>Puts the downloaded AppImage in the place of the running one (same folder: an atomic rename).</summary>
    public static void ReplaceAppImage(string downloaded, string appImage)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("A atualização do Windows é pela Microsoft Store ou pelo App Installer.");
        File.SetUnixFileMode(downloaded, File.GetUnixFileMode(appImage) | UnixFileMode.UserExecute);
        File.Move(downloaded, appImage, overwrite: true);
    }
}
