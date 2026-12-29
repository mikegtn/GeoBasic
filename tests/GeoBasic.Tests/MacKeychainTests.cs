using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using GeoBasic.Core;

[SupportedOSPlatform("macos")]
internal static class MacKeychainTests
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";

    internal static void CheckRouting()
    {
        if (CredentialLibrary.Store is not MacKeychainStore)
            throw new InvalidOperationException("Credentials did not select the macOS Keychain.");
    }

    // A private keychain outside ~/Library/Keychains. No changes to the default or the search list.
    internal static void Run(string directory)
    {
        CheckRouting();
        string path = Path.Combine(directory, "geobasic-test.keychain");
        byte[] password = RandomNumberGenerator.GetBytes(32);
        Check(SecKeychainGetUserInteractionAllowed(out byte interaction));
        Check(SecKeychainSetUserInteractionAllowed(0));
        try
        {
            Check(SecKeychainCreate(path, (uint)password.Length, password, 0, 0, out nint keychain));
            if (keychain == 0) throw new InvalidOperationException("No private keychain was created.");
            try
            {
                using var store = CredentialLibrary.Substitute(new MacKeychainStore(keychain));
                CredentialTests.StoreLifecycle();
                RunProgram(directory, keychain, password);
            }
            finally
            {
                try { Check(SecKeychainDelete(keychain)); }
                finally { CFRelease(keychain); }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
            Check(SecKeychainSetUserInteractionAllowed(interaction));
        }
    }

    private static void RunProgram(string directory, nint keychain, byte[] password)
    {
        string name = $"Géobasic {Guid.NewGuid():N} 🚆";
        string program = Path.Combine(directory, "keychain.bas");
        string compiled = Path.ChangeExtension(program, ".blc");
        File.WriteAllText(program, $$"""
            Import Credentials
            Dim name = "{{name.ToUpperInvariant()}}"
            Print Credentials.Read(name) = "first"
            Credentials.Save(name, "second 🚆")
            Print Credentials.Read("{{name}}") = "second 🚆"
            Credentials.Save(name, "")
            Print Credentials.Read(name) = ""
            Print Credentials.Remove(name)
            Print Credentials.Remove(name)
            Print Credentials.Read(name) = Nothing
            """);
        BasicEngine.CompileFile(program, compiled);
        foreach (string entry in new[] { program, compiled })
        {
            // This is the same entry point used by save-credential.
            if (UserCredentials.Save(name, "first") != "the macOS Keychain")
                throw new InvalidOperationException("save-credential did not report the macOS Keychain.");
            Check(FindEntry(keychain, name));
            Check(SecKeychainLock(keychain));
            var store = CredentialLibrary.Store;
            ExpectLocked(() => store.Read(name, default));
            ExpectLocked(() => store.Save(name, "must stay private", default));
            ExpectLocked(() => store.Remove(name, default));
            Check(SecKeychainUnlock(keychain, (uint)password.Length, password, 1));
            using var output = new StringWriter();
            BasicEngine.RunFile(entry, output);
            if (output.ToString().ReplaceLineEndings("\n") != "True\nTrue\nTrue\nTrue\nFalse\nTrue\n")
                throw new InvalidOperationException($"Keychain round trip failed for {Path.GetExtension(entry)}.");
            if (FindEntry(keychain, name) != -25300)
                throw new InvalidOperationException("The item remains in the private keychain after removal.");
        }
    }

    // Check the native record independently without requesting any password data.
    private static int FindEntry(nint keychain, string name)
    {
        byte[] service = "uk.geoshade.GeoBasic"u8.ToArray();
        byte[] account = Encoding.UTF8.GetBytes(name.ToLowerInvariant());
        return SecKeychainFindGenericPassword(keychain, (uint)service.Length, service, (uint)account.Length, account, 0, 0, 0);
    }

    private static void ExpectLocked(Action action)
    {
        try { action(); }
        catch (CredentialStoreException error)
        {
            if (error.Message.Contains("locked", StringComparison.OrdinalIgnoreCase) &&
                !error.Message.Contains("must stay private")) return;
        }
        throw new InvalidOperationException("A locked keychain must produce a safe, explicit error.");
    }

    private static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException($"Private keychain operation failed with OSStatus {status}.");
    }

    [DllImport(Security)] private static extern int SecKeychainCreate([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        uint length, byte[] password, byte prompt, nint access, out nint keychain);
    [DllImport(Security)] private static extern int SecKeychainGetUserInteractionAllowed(out byte allowed);
    [DllImport(Security)] private static extern int SecKeychainSetUserInteractionAllowed(byte allowed);
    [DllImport(Security)] private static extern int SecKeychainLock(nint keychain);
    [DllImport(Security)] private static extern int SecKeychainUnlock(nint keychain, uint length, byte[] password, byte usePassword);
    [DllImport(Security)] private static extern int SecKeychainDelete(nint keychain);
    [DllImport(Security)] private static extern int SecKeychainFindGenericPassword(nint keychain,
        uint serviceLength, byte[] service, uint accountLength, byte[] account, nint length, nint data, nint item);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint value);
}
