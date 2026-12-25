using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Generic credentials in Windows Credential Manager, which encrypts them for the signed-in user.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsCredentialStore : ICredentialStore
{
    private const string TargetPrefix = "GeoBasic:";
    private const uint GenericCredential = 1;
    private const uint PersistOnThisComputer = 2;
    private const int NotFound = 1168;
    private const int NoSuchLogonSession = 1312;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public string Description => "Windows Credential Manager";

    public string? Read(string name, CancellationToken cancellation)
    {
        if (!CredRead(TargetPrefix + name, GenericCredential, 0, out nint found))
            return Marshal.GetLastPInvokeError() is var error && error == NotFound ? null : throw Failure("read", error);
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(found);
            var bytes = new byte[credential.SecretSize];
            if (bytes.Length != 0) Marshal.Copy(credential.Secret, bytes, 0, bytes.Length);
            try
            {
                string secret = StrictUtf8.GetString(bytes);
                // Entries typed into Credential Manager itself are UTF-16, which shows up as zero bytes.
                if (secret.Contains('\0')) throw NotSavedByGeoBasic(name);
                return secret;
            }
            catch (DecoderFallbackException) { throw NotSavedByGeoBasic(name); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { CredFree(found); }
    }

    public void Save(string name, string secret, CancellationToken cancellation)
    {
        var bytes = StrictUtf8.GetBytes(secret);
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        nint target = Marshal.StringToCoTaskMemUni(TargetPrefix + name);
        nint user = Marshal.StringToCoTaskMemUni("GeoBasic");
        try
        {
            var credential = new Credential
            {
                Type = GenericCredential,
                TargetName = target,
                SecretSize = (uint)bytes.Length,
                Secret = bytes.Length == 0 ? 0 : pinned.AddrOfPinnedObject(),
                Persist = PersistOnThisComputer,
                UserName = user
            };
            if (!CredWrite(credential, 0))
                throw Failure("save", Marshal.GetLastPInvokeError());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            pinned.Free();
            Marshal.FreeCoTaskMem(target);
            Marshal.FreeCoTaskMem(user);
        }
    }

    public bool Remove(string name, CancellationToken cancellation) =>
        CredDelete(TargetPrefix + name, GenericCredential, 0) ||
        (Marshal.GetLastPInvokeError() is var error && error == NotFound ? false : throw Failure("remove", error));

    private static CredentialStoreException NotSavedByGeoBasic(string name) =>
        new($"The credential '{name}' was not saved by GeoBasic. Save it again with: geobasic save-credential \"{name}\"");

    private static CredentialStoreException Failure(string action, int error) => new(error == NoSuchLogonSession
        ? "Windows Credential Manager isn't available in this session. Windows does not provide it over SSH or to some services. Use an environment variable instead."
        : $"Windows Credential Manager could not {action} the credential: {new Win32Exception(error).Message}");

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public nint TargetName;
        public nint Comment;
        public long LastWritten;
        public uint SecretSize;
        public nint Secret;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public nint TargetAlias;
        public nint UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out nint credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(in Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint credential);
}
