using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Decisao.Desktop.Core.Platform;

/// <summary>
/// Seals the refresh token kept in the local database (docs/12 §1 Identidade) so another user of the
/// computer cannot take the session. The sealed text says how it was sealed (a prefix), so a database
/// moved to another system or user fails to open it instead of reading garbage: the operator signs in.
/// </summary>
public interface ISecretSealer
{
    /// <summary>The secret sealed; <paramref name="slot"/> names it (the company), so sealing again replaces it.</summary>
    string Seal(string secret, string slot);

    /// <summary>The secret, or a CryptographicException when this user cannot open it.</summary>
    string Unseal(string sealedText);
}

public static class SecretSealer
{
    /// <summary>The one of this system: DPAPI on Windows; the Keychain on macOS; the Secret Service on Linux;
    /// the folder of the user when there is no keyring.</summary>
    public static ISecretSealer ForThisSystem() =>
        OperatingSystem.IsWindows() ? new DpapiSealer()
        : OperatingSystem.IsMacOS() ? new KeychainSealer()
        : new SecretServiceSealer();
}

/// <summary>Windows: CryptProtectData for the current user (only that user of Windows opens it).</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSealer : ISecretSealer
{
    const string Prefix = "dpapi:";
    static readonly byte[] Entropy = "decisao.net desktop"u8.ToArray();

    public string Seal(string secret, string slot) =>
        Prefix + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));

    public string Unseal(string sealedText)
    {
        if (!sealedText.StartsWith(Prefix, StringComparison.Ordinal))
            throw new CryptographicException("Selado de outra forma.");
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(sealedText[Prefix.Length..]), Entropy,
            DataProtectionScope.CurrentUser));
    }
}

/// <summary>
/// Linux: the Secret Service (the keyring of GNOME or KDE) through secret-tool (libsecret), the secret
/// under the key of the company, whose name goes to the database. Without it (no keyring, a minimal desktop),
/// the secret stays in the database, whose folder only the user reads (0700, AppSettings).
/// </summary>
public sealed class SecretServiceSealer : ISecretSealer
{
    const string KeyringPrefix = "keyring:";
    const string FolderPrefix = "folder:";

    public string Seal(string secret, string slot)
    {
        var key = slot;
        return Run("secret-tool", ["store", "--label=decisao.net", "service", "decisao.net-desktop", "key", key], secret) is not null
            ? KeyringPrefix + key
            : FolderPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
    }

    public string Unseal(string sealedText)
    {
        if (sealedText.StartsWith(FolderPrefix, StringComparison.Ordinal))
            return Encoding.UTF8.GetString(Convert.FromBase64String(sealedText[FolderPrefix.Length..]));
        if (!sealedText.StartsWith(KeyringPrefix, StringComparison.Ordinal))
            throw new CryptographicException("Selado de outra forma.");
        var secret = Run("secret-tool", ["lookup", "service", "decisao.net-desktop", "key", sealedText[KeyringPrefix.Length..]], null);
        return string.IsNullOrEmpty(secret) ? throw new CryptographicException("O chaveiro não tem a sessão.") : secret.TrimEnd('\n');
    }

    /// <summary>The output of the tool (secret-tool, security), or null when it is missing or failed.</summary>
    internal static string? Run(string tool, string[] args, string? input)
    {
        try
        {
            var start = new ProcessStartInfo(tool)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in args)
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null)
                return null;
            if (input is not null)
                process.StandardInput.Write(input);
            process.StandardInput.Close();
            // Read while it runs: a ReadToEnd first would wait for the tool to end (a keyring that
            // asks to be unlocked never does), and the time limit below would never start
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // the tool is not installed
        }
    }
}
