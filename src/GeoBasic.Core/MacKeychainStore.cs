using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Generic passwords in the user's file-based macOS Keychain. An explicit keychain is borrowed.</summary>
[SupportedOSPlatform("macos")]
internal sealed class MacKeychainStore(nint selectedKeychain = 0) : ICredentialStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int UserDomain = 0, ItemNotFound = -25300, DuplicateItem = -25299;
    private const uint Unlocked = 1, Utf8 = 0x08000100;
    private static readonly Lazy<nint> SecurityLibrary = new(() => NativeLibrary.Load(Security));
    private static readonly Lazy<nint> FoundationLibrary = new(() => NativeLibrary.Load(CoreFoundation));
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public string Description => "the macOS Keychain";

    public string? Read(string name, CancellationToken cancellation) => WithItem(name, cancellation, (query, _) =>
    {
        Set(query, "kSecReturnData", Marshal.ReadIntPtr(Foundation("kCFBooleanTrue")));
        int status = SecItemCopyMatching(query, out nint data);
        if (status == ItemNotFound) return null;
        Check(status, "read");
        if (data == 0) throw InvalidData();
        try
        {
            var bytes = new byte[CFDataGetLength(data)];
            try
            {
                if (bytes.Length != 0) Marshal.Copy(CFDataGetBytePtr(data), bytes, 0, bytes.Length);
                if (bytes is [0]) return string.Empty;
                if (bytes.AsSpan().Contains((byte)0)) throw InvalidData();
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException) { throw InvalidData(); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { CFRelease(data); }
    });

    public void Save(string name, string secret, CancellationToken cancellation) => WithItem(name, cancellation, (query, keychain) =>
    {
        // A zero-length SecItemUpdate can succeed without changing the previous
        // password on a file keychain. A single NUL cannot be a GeoBasic secret
        // and represents an empty value without deleting and recreating the item.
        byte[] bytes = secret.Length == 0 ? [0] : StrictUtf8.GetBytes(secret);
        nint data = 0, changes = 0;
        try
        {
            data = Require(CFDataCreate(0, bytes, bytes.Length));
            changes = Dictionary();
            Set(changes, "kSecValueData", data);
            int status = SecItemUpdate(query, changes);
            if (status == ItemNotFound)
            {
                // SecItemAdd takes one destination. Queries take a list of keychains to search.
                nint attributes = Require(CFDictionaryCreateMutableCopy(0, 0, query));
                try
                {
                    CFDictionaryRemoveValue(attributes, Sec("kSecMatchSearchList"));
                    Set(attributes, "kSecUseKeychain", keychain);
                    Set(attributes, "kSecValueData", data);
                    status = SecItemAdd(attributes, 0);
                }
                finally { CFRelease(attributes); }
                // Another process can create the same account between the update and the add.
                if (status == DuplicateItem) status = SecItemUpdate(query, changes);
            }
            Check(status, "save");
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (changes != 0) CFRelease(changes);
            if (data != 0) CFRelease(data);
        }
    });

    public bool Remove(string name, CancellationToken cancellation) => WithItem(name, cancellation, (query, _) =>
    {
        int status = SecItemDelete(query);
        if (status == ItemNotFound) return false;
        Check(status, "remove");
        return true;
    });

    // An unbundled command-line tool cannot rely on app entitlements for the data protection keychain.
    // Use the same single file keychain for every operation. A normal search would also include System.
    private T WithItem<T>(string name, CancellationToken cancellation, Func<nint, nint, T> action)
    {
        cancellation.ThrowIfCancellationRequested();
        nint keychain = selectedKeychain, query = 0;
        try
        {
            if (keychain == 0) Check(SecKeychainCopyDomainDefault(UserDomain, out keychain), "open");
            Require(keychain);
            Check(SecKeychainGetStatus(keychain, out uint state), "open");
            if ((state & Unlocked) == 0)
                throw new CredentialStoreException("The macOS Keychain is locked. Unlock it in Keychain Access or use an environment variable instead.");
            query = Dictionary();
            Set(query, "kSecClass", Sec("kSecClassGenericPassword"));
            SetCreated(query, "kSecAttrService", CFStringCreateWithCString(0, "uk.geoshade.GeoBasic", Utf8));
            SetCreated(query, "kSecAttrAccount", CFStringCreateWithCString(0, name.ToLowerInvariant(), Utf8));
            SetCreated(query, "kSecMatchSearchList", CFArrayCreate(0, [keychain], 1, Foundation("kCFTypeArrayCallBacks")));
            cancellation.ThrowIfCancellationRequested();
            return action(query, keychain);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new CredentialStoreException("The macOS Keychain is unavailable. Use an environment variable instead.");
        }
        finally
        {
            if (query != 0) CFRelease(query);
            if (selectedKeychain == 0 && keychain != 0) CFRelease(keychain);
        }
    }

    private static void Check(int status, string action)
    {
        if (status == 0) return;
        throw new CredentialStoreException(status switch
        {
            -25308 or -25293 or -128 => "macOS denied access to the Keychain. Unlock it and allow access, or use an environment variable instead.",
            -25307 or -25291 or -25294 => "There is no available macOS Keychain in this session. Sign in or use an environment variable instead.",
            _ => $"The macOS Keychain could not {action} the credential (OSStatus {status})."
        });
    }

    private static CredentialStoreException InvalidData() => new("The macOS Keychain item is not a valid GeoBasic credential. Save it again.");
    private static nint Require(nint value) => value != 0 ? value : throw new CredentialStoreException("The macOS Keychain is unavailable.");
    private static nint Foundation(string symbol) => NativeLibrary.GetExport(FoundationLibrary.Value, symbol);
    private static nint Sec(string symbol) => Marshal.ReadIntPtr(NativeLibrary.GetExport(SecurityLibrary.Value, symbol));
    private static nint Dictionary() => Require(CFDictionaryCreateMutable(0, 0,
        Foundation("kCFTypeDictionaryKeyCallBacks"), Foundation("kCFTypeDictionaryValueCallBacks")));
    private static void Set(nint dictionary, string key, nint value) => CFDictionarySetValue(dictionary, Sec(key), value);

    private static void SetCreated(nint dictionary, string key, nint value)
    {
        Require(value);
        try { Set(dictionary, key, value); }
        finally { CFRelease(value); } // The dictionary retains the value.
    }

    [DllImport(Security)] private static extern int SecKeychainCopyDomainDefault(int domain, out nint keychain);
    [DllImport(Security)] private static extern int SecKeychainGetStatus(nint keychain, out uint status);
    [DllImport(Security)] private static extern int SecItemCopyMatching(nint query, out nint result);
    [DllImport(Security)] private static extern int SecItemUpdate(nint query, nint changes);
    [DllImport(Security)] private static extern int SecItemAdd(nint attributes, nint result);
    [DllImport(Security)] private static extern int SecItemDelete(nint query);
    [DllImport(CoreFoundation)] private static extern nint CFStringCreateWithCString(nint allocator,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CoreFoundation)] private static extern nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keys, nint values);
    [DllImport(CoreFoundation)] private static extern nint CFDictionaryCreateMutableCopy(nint allocator, nint capacity, nint source);
    [DllImport(CoreFoundation)] private static extern void CFDictionarySetValue(nint dictionary, nint key, nint value);
    [DllImport(CoreFoundation)] private static extern void CFDictionaryRemoveValue(nint dictionary, nint key);
    [DllImport(CoreFoundation)] private static extern nint CFArrayCreate(nint allocator, nint[] values, nint count, nint callbacks);
    [DllImport(CoreFoundation)] private static extern nint CFDataCreate(nint allocator, byte[] bytes, nint length);
    [DllImport(CoreFoundation)] private static extern nint CFDataGetLength(nint data);
    [DllImport(CoreFoundation)] private static extern nint CFDataGetBytePtr(nint data);
    [DllImport(CoreFoundation)] private static extern void CFRelease(nint value);
}
