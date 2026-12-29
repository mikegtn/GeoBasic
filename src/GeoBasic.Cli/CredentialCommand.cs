using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using GeoBasic.Core;

namespace GeoBasic.Cli;

internal static class CredentialCommand
{
    internal static int Execute(string[] arguments, TextReader input, TextWriter output)
    {
        if (arguments.Length > 2)
            throw new ArgumentException("Give only the name, in quotation marks if it has spaces. " +
                "GeoBasic asks for the secret, because the shell keeps a command and its arguments in its history.");
        if (arguments.Length != 2)
            throw new ArgumentException("Usage: save-credential <name>");

        string name = arguments[1];
        // Refuse a bad name before anyone types a secret.
        UserCredentials.CheckName(name);
        string? secret;
        if (Console.IsInputRedirected)
            secret = input.ReadLine();
        else
        {
            string prompt = $"Secret for {name} (not shown): ";
            secret = OperatingSystem.IsWindows() ? ReadHidden(prompt, output) :
                OperatingSystem.IsMacOS() ? ReadHiddenOnMac(prompt) : ReadHiddenOnTerminal(prompt);
        }
        if (string.IsNullOrEmpty(secret))
            throw new CredentialStoreException("No secret was given, so nothing was saved.");
        output.WriteLine($"Saved {name} in {UserCredentials.Save(name, secret)}.");
        return 0;
    }

    private static string ReadHidden(string prompt, TextWriter output)
    {
        output.Write(prompt);
        var typed = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                output.WriteLine();
                return typed.ToString();
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                // An emoji and some other characters take two chars. Leaving half of one would spoil the secret.
                bool pair = typed.Length > 1 && char.IsSurrogatePair(typed[^2], typed[^1]);
                typed.Length = Math.Max(0, typed.Length - (pair ? 2 : 1));
            }
            else if (!char.IsControl(key.KeyChar))
                typed.Append(key.KeyChar);
        }
    }

    // On Linux, .NET turns the terminal's echo off for one key at a time, so a pasted secret can appear between keys.
    // The C library keeps it off from before the prompt until the end of the line.
    private static string? ReadHiddenOnTerminal(string prompt)
    {
        nint typed = getpass(prompt);
        if (typed == 0) return null;
        string? secret = Marshal.PtrToStringUTF8(typed);
        for (int offset = 0; Marshal.ReadByte(typed, offset) != 0; offset++)
            Marshal.WriteByte(typed, offset, 0);
        // Ctrl+C arrives as a character while the C library is reading.
        return secret is not null && secret.Any(char.IsControl) ? null : secret;
    }

    [DllImport("libc.so.6")]
    private static extern nint getpass([MarshalAs(UnmanagedType.LPUTF8Str)] string prompt);

    // On macOS the terminal line discipline limits canonical input to 1,024 bytes.
    // Reject a full line rather than risk saving a truncated password.
    private static string? ReadHiddenOnMac(string prompt)
    {
        const int RequireTerminal = 0x02; // RPP_REQUIRE_TTY, with echo off by default
        byte[] typed = new byte[1024];
        // Distinguish the terminator written by readpassphrase from an input NUL.
        Array.Fill(typed, (byte)0xff);
        try
        {
            if (readpassphrase(prompt, typed, (nuint)typed.Length, RequireTerminal) == 0) return null;
            int length = Array.LastIndexOf(typed, (byte)0);
            if (length <= 0) return null;
            if (length == typed.Length - 1)
                throw new CredentialStoreException("The secret fills the macOS terminal input buffer. Use redirected standard input for long secrets. Nothing was saved.");
            var secret = new UTF8Encoding(false, true).GetString(typed, 0, length);
            return secret.Any(char.IsControl) ? null : secret;
        }
        catch (DecoderFallbackException) { throw new CredentialStoreException("The credential is not valid text."); }
        finally { CryptographicOperations.ZeroMemory(typed); }
    }

    [DllImport("/usr/lib/libSystem.B.dylib")]
    private static extern nint readpassphrase([MarshalAs(UnmanagedType.LPUTF8Str)] string prompt,
        [In, Out] byte[] buffer, nuint size, int flags);
}
