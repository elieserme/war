using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Decisao.Desktop.Core.Platform;

/// <summary>
/// macOS: the Keychain of the user through Security.framework (SecItem), a generic password under the
/// service of the app and the account of the company, only on this Mac and after the first unlock. It
/// works inside the App Sandbox of the Mac App Store (the item belongs to the app). Without the
/// Keychain, the folder, as on Linux.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class KeychainSealer : ISecretSealer
{
    const string Service = "decisao.net-desktop";
    const string KeychainPrefix = "keychain:";
    const string FolderPrefix = "folder:";

    public string Seal(string secret, string slot) =>
        Keychain.Store(Service, slot, Encoding.UTF8.GetBytes(secret))
            ? KeychainPrefix + slot
            : FolderPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));

    public string Unseal(string sealedText)
    {
        if (sealedText.StartsWith(FolderPrefix, StringComparison.Ordinal))
            return Encoding.UTF8.GetString(Convert.FromBase64String(sealedText[FolderPrefix.Length..]));
        if (!sealedText.StartsWith(KeychainPrefix, StringComparison.Ordinal))
            throw new CryptographicException("Selado de outra forma.");
        var secret = Keychain.Find(Service, sealedText[KeychainPrefix.Length..]);
        return secret is null ? throw new CryptographicException("O Keychain não tem a sessão.") : Encoding.UTF8.GetString(secret);
    }
}

/// <summary>The few calls of CoreFoundation and Security.framework the sealer needs.</summary>
[SupportedOSPlatform("macos")]
static class Keychain
{
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string Security = "/System/Library/Frameworks/Security.framework/Security";
    const int Success = 0;

    [DllImport(CoreFoundation)]
    static extern IntPtr CFStringCreateWithCharacters(IntPtr allocator, [MarshalAs(UnmanagedType.LPWStr)] string chars, nint length);

    [DllImport(CoreFoundation)]
    static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);

    [DllImport(CoreFoundation)]
    static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, nint count, IntPtr keyCallBacks, IntPtr valueCallBacks);

    [DllImport(CoreFoundation)]
    static extern nint CFDataGetLength(IntPtr data);

    [DllImport(CoreFoundation)]
    static extern IntPtr CFDataGetBytePtr(IntPtr data);

    [DllImport(CoreFoundation)]
    static extern void CFRelease(IntPtr value);

    [DllImport(Security)]
    static extern int SecItemAdd(IntPtr attributes, IntPtr result);

    [DllImport(Security)]
    static extern int SecItemDelete(IntPtr query);

    [DllImport(Security)]
    static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

    /// <summary>The constants the frameworks export (each a pointer to the CFString or the CFBoolean).</summary>
    sealed class Names
    {
        public readonly IntPtr Class, GenericPassword, Service, Account, ValueData, ReturnData, MatchLimit, MatchLimitOne,
            Accessible, AfterFirstUnlockThisDeviceOnly, True, KeyCallBacks, ValueCallBacks;

        public Names()
        {
            var cf = NativeLibrary.Load(CoreFoundation);
            var sec = NativeLibrary.Load(Security);
            IntPtr Value(IntPtr library, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
            Class = Value(sec, "kSecClass");
            GenericPassword = Value(sec, "kSecClassGenericPassword");
            Service = Value(sec, "kSecAttrService");
            Account = Value(sec, "kSecAttrAccount");
            ValueData = Value(sec, "kSecValueData");
            ReturnData = Value(sec, "kSecReturnData");
            MatchLimit = Value(sec, "kSecMatchLimit");
            MatchLimitOne = Value(sec, "kSecMatchLimitOne");
            Accessible = Value(sec, "kSecAttrAccessible");
            AfterFirstUnlockThisDeviceOnly = Value(sec, "kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly");
            True = Value(cf, "kCFBooleanTrue");
            // The callbacks are structs: their address goes to CFDictionaryCreate
            KeyCallBacks = NativeLibrary.GetExport(cf, "kCFTypeDictionaryKeyCallBacks");
            ValueCallBacks = NativeLibrary.GetExport(cf, "kCFTypeDictionaryValueCallBacks");
        }
    }

    static readonly Lazy<Names> names = new(() => new Names());

    /// <summary>Replaces the item of the account; false when the Keychain refused (or there is none).</summary>
    public static bool Store(string service, string account, byte[] secret)
    {
        try
        {
            var n = names.Value;
            using var s = new CF(CFStringCreateWithCharacters(IntPtr.Zero, service, service.Length));
            using var a = new CF(CFStringCreateWithCharacters(IntPtr.Zero, account, account.Length));
            using var data = new CF(CFDataCreate(IntPtr.Zero, secret, secret.Length));
            using (var query = Dictionary(n, [n.Class, n.Service, n.Account], [n.GenericPassword, s.Ref, a.Ref]))
                SecItemDelete(query.Ref);
            using var item = Dictionary(n, [n.Class, n.Service, n.Account, n.ValueData, n.Accessible],
                [n.GenericPassword, s.Ref, a.Ref, data.Ref, n.AfterFirstUnlockThisDeviceOnly]);
            return SecItemAdd(item.Ref, IntPtr.Zero) == Success;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The secret of the account, or null.</summary>
    public static byte[]? Find(string service, string account)
    {
        try
        {
            var n = names.Value;
            using var s = new CF(CFStringCreateWithCharacters(IntPtr.Zero, service, service.Length));
            using var a = new CF(CFStringCreateWithCharacters(IntPtr.Zero, account, account.Length));
            using var query = Dictionary(n, [n.Class, n.Service, n.Account, n.ReturnData, n.MatchLimit],
                [n.GenericPassword, s.Ref, a.Ref, n.True, n.MatchLimitOne]);
            if (SecItemCopyMatching(query.Ref, out var found) != Success || found == IntPtr.Zero)
                return null;
            using var data = new CF(found);
            var bytes = new byte[CFDataGetLength(data.Ref)];
            Marshal.Copy(CFDataGetBytePtr(data.Ref), bytes, 0, bytes.Length);
            return bytes;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    static CF Dictionary(Names n, IntPtr[] keys, IntPtr[] values) =>
        new(CFDictionaryCreate(IntPtr.Zero, keys, values, keys.Length, n.KeyCallBacks, n.ValueCallBacks));

    /// <summary>A CoreFoundation object created here, released at the end of its using.</summary>
    readonly struct CF(IntPtr value) : IDisposable
    {
        public IntPtr Ref => value != IntPtr.Zero ? value : throw new InvalidOperationException("CoreFoundation não criou o objeto.");

        public void Dispose()
        {
            if (value != IntPtr.Zero)
                CFRelease(value);
        }
    }
}
