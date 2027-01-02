using System.Text;

namespace GeoBasic.Core;

#if !GEOBASIC_BROWSER
/// <summary>Keeps named secrets for the signed-in user. Each operating system has its own implementation.</summary>
internal interface ICredentialStore
{
    /// <summary>Names the store in messages, as in "Saved Dropbox in Windows Credential Manager".</summary>
    string Description { get; }

    /// <summary>Returns null only if the store was searched and has no such entry.</summary>
    string? Read(string name, CancellationToken cancellation);
    void Save(string name, string secret, CancellationToken cancellation);
    bool Remove(string name, CancellationToken cancellation);
}

/// <summary>Explains why a store could not be used. The message never includes the secret.</summary>
public sealed class CredentialStoreException(string message) : Exception(message);

/// <summary>Saves secrets for programs from outside them, such as from the command line.</summary>
public static class UserCredentials
{
    public static void CheckName(string name) => CredentialLibrary.CheckName(name);

    /// <summary>Saves or replaces a secret, and returns a description of the store that now holds it.</summary>
    public static string Save(string name, string secret)
    {
        CredentialLibrary.Save(name, secret, CancellationToken.None);
        return CredentialLibrary.Store.Description;
    }
}
#endif

/// <summary>Optional native module for secrets in the operating system's credential store.</summary>
internal static class CredentialLibrary
{
    internal const string ModuleName = "Credentials";
    private const int MaxNameLength = 128;

    // The limit of Windows Credential Manager. It applies everywhere, so that a program
    // which works on Linux or macOS does not fail on Windows with the same secret.
    private const int MaxSecretBytes = 2560;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Dictionary<string, (string Result, string[] Parameters)> Signatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Credentials.Read"] = ("String?", ["String"]),
        ["Credentials.Save"] = ("Void", ["String", "String"]),
        ["Credentials.Remove"] = ("Boolean", ["String"])
    };

#if !GEOBASIC_BROWSER
    private static readonly Lazy<ICredentialStore> SystemStore = new(CreateSystemStore);
    private static ICredentialStore? substitute;

    internal static ICredentialStore Store => substitute ?? SystemStore.Value;
#endif

    internal static bool IsBuiltIn(string name) => Signatures.ContainsKey(name);

    internal static string CheckCall(string name, IReadOnlyList<string> arguments, SourceSpan span)
    {
        var (result, parameters) = Signatures[name];
        if (arguments.Count != parameters.Length)
            throw new BasicException(span, $"'{name}' expects {parameters.Length} argument{(parameters.Length == 1 ? "" : "s")}, but received {arguments.Count}.");
        for (int index = 0; index < parameters.Length; index++)
            if (arguments[index] != parameters[index])
                throw new BasicException(span, $"'{name}' expects {parameters[index]} for argument {index + 1}, but received {arguments[index]}." + OptionalValues.Advice(parameters[index], arguments[index]));
        return result;
    }

#if !GEOBASIC_BROWSER
    internal static object? Invoke(string name, IReadOnlyList<object?> arguments, SourceSpan span, CancellationToken cancellation)
    {
        string entry = (string)arguments[0]!;
        try
        {
            switch (name.ToUpperInvariant())
            {
                case "CREDENTIALS.READ":
                    CheckName(entry);
                    return Store.Read(entry, cancellation);
                case "CREDENTIALS.SAVE":
                    Save(entry, (string)arguments[1]!, cancellation);
                    return null;
                case "CREDENTIALS.REMOVE":
                    CheckName(entry);
                    return Store.Remove(entry, cancellation);
                default:
                    throw new InvalidOperationException($"Unknown credential routine '{name}'.");
            }
        }
        catch (CredentialStoreException error)
        {
            throw new BasicException(span, error.Message);
        }
    }

    internal static void Save(string name, string secret, CancellationToken cancellation)
    {
        CheckName(name);
        CheckSecret(secret);
        Store.Save(name, secret, cancellation);
    }

    internal static void CheckName(string name)
    {
        if (name.Length is 0 or > MaxNameLength || name != name.Trim() || name.Any(char.IsControl))
            throw new CredentialStoreException(
                $"A credential name must have between 1 and {MaxNameLength} characters, with no spaces at either end and no control characters.");
        // The Unix stores encode names as UTF-8. Replacement characters could select another account.
        try { StrictUtf8.GetByteCount(name); }
        catch (EncoderFallbackException) { throw new CredentialStoreException("The credential name is not valid text."); }
    }

    private static void CheckSecret(string secret)
    {
        // The Linux store keeps secrets as C strings, which end at the first such character.
        if (secret.Contains('\0'))
            throw new CredentialStoreException("A credential cannot contain character code 0.");
        int size;
        try { size = StrictUtf8.GetByteCount(secret); }
        catch (EncoderFallbackException) { throw new CredentialStoreException("The credential is not valid text."); }
        if (size > MaxSecretBytes)
            throw new CredentialStoreException($"A credential can have up to 2,560 bytes, but this one has {size:N0}.");
    }

    private static ICredentialStore CreateSystemStore() =>
        OperatingSystem.IsWindows() ? new WindowsCredentialStore() :
        OperatingSystem.IsLinux() ? new SecretServiceStore() :
        OperatingSystem.IsMacOS() ? new MacKeychainStore() :
        throw new CredentialStoreException("Credentials needs Windows, Linux or macOS.");

    /// <summary>Replaces the store until the result is disposed, for tests that must not touch real secrets.</summary>
    internal static IDisposable Substitute(ICredentialStore store)
    {
        substitute = store;
        return new Restoration();
    }

    private sealed class Restoration : IDisposable
    {
        public void Dispose() => substitute = null;
    }
#endif
}
