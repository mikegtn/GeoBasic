using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace GeoBasic.Core;

/// <summary>Reads and changes whether files can be read and written, using the operating system's own settings.</summary>
internal static class FileAccessRights
{
    private const UnixFileMode Read = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode Write = UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    /// <summary>Whether the program can read or write an existing file or directory. False when there is none.</summary>
    internal static bool IsAllowed(string path, bool write)
    {
        if (!Path.Exists(path))
            return false;
        path = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
            return CanOpen(path, write);
        // The administrator account passes every check, so report the setting it would otherwise follow.
        if (Environment.IsPrivilegedProcess)
            return (File.GetUnixFileMode(Target(path)) & (write ? UnixFileMode.UserWrite : UnixFileMode.UserRead)) != 0;
        const int readAccess = 4, writeAccess = 2;
        return access(path, write ? writeAccess : readAccess) == 0;
    }

    /// <summary>Taking a right away takes it from everyone. Giving it back gives it to the owner alone.</summary>
    internal static void Allow(string path, bool write, bool allowed)
    {
        // On Linux, other users may still have a right which the program itself does not.
        if (IsAllowed(path, write) == allowed && (allowed || OperatingSystem.IsWindows()))
            return;
        string target = Target(path);
        if (OperatingSystem.IsWindows())
        {
            if (!write)
                throw new NotSupportedException("Windows has no setting of this kind for reading. Change the file's security permissions instead.");
            if (Directory.Exists(target))
                throw new NotSupportedException("Windows applies its read-only setting to files, not to directories.");
            var attributes = File.GetAttributes(target);
            File.SetAttributes(target, allowed ? attributes & ~FileAttributes.ReadOnly : attributes | FileAttributes.ReadOnly);
        }
        else
        {
            var mode = File.GetUnixFileMode(target);
            File.SetUnixFileMode(target, allowed
                ? mode | (write ? UnixFileMode.UserWrite : UnixFileMode.UserRead)
                : mode & ~(write ? Write : Read));
        }
        if (IsAllowed(target, write) != allowed)
            throw new UnauthorizedAccessException($"The permissions on '{target}' did not change. Another setting on this system controls them.");
    }

    private static string Target(string path) => File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;

    [SupportedOSPlatform("windows")]
    private static bool CanOpen(string path, bool write)
    {
        const uint readData = 1, writeData = 2, openExisting = 3, allowDirectories = 0x02000000;
        const int sharingViolation = 32;
        if (path.Length >= 248 && !path.StartsWith(@"\\", StringComparison.Ordinal))
            path = @"\\?\" + path;
        using var handle = CreateFileW(path, write ? writeData : readData,
            FileShare.ReadWrite | FileShare.Delete, 0, openExisting, allowDirectories, 0);
        // A file that another program has locked is still one this program has the right to use.
        return !handle.IsInvalid || Marshal.GetLastPInvokeError() == sharingViolation;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint creation, uint flags, nint template);

    [DllImport("libc", CharSet = CharSet.Ansi)]
    private static extern int access(string path, int mode);
}
