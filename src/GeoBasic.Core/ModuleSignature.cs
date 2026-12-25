using System.Security.Cryptography;
using System.Text;

namespace GeoBasic.Core;

/// <summary>
/// Checks who published a module. The publisher signs its name, version and SHA-256 checksum with a private key that
/// is kept away from the website, so someone who can change the website cannot publish a module.
/// </summary>
internal static class ModuleSignature
{
    private const string ResourceName = "GeoBasic.Core.ModuleSigningKeys.txt";

    /// <summary>The keys accepted for the official repository. A development build can have none.</summary>
    internal static IReadOnlyList<string> OfficialKeys { get; } = ReadOfficialKeys();

    /// <summary>The exact text that a publisher signs. repository/sign.cs writes the same text.</summary>
    internal static byte[] Statement(string name, string version, string sha256) =>
        Encoding.UTF8.GetBytes($"GeoBasic module 1\n{name}\n{version}\n{sha256}\n");

    internal static bool IsValid(RepositoryModule module, IEnumerable<string> keys)
    {
        byte[] statement = Statement(module.Name, module.Version, module.Sha256);
        var signature = new byte[64];
        return Convert.TryFromBase64String(module.Signature, signature, out int length) && length == signature.Length &&
            keys.Any(key => Verify(key, statement, signature));
    }

    internal static bool IsKey(string text)
    {
        try
        {
            using var key = Import(text);
            return true;
        }
        catch (Exception error) when (error is FormatException or CryptographicException)
        {
            return false;
        }
    }

    private static bool Verify(string text, byte[] statement, byte[] signature)
    {
        using var key = Import(text);
        return key.VerifyData(statement, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private static ECDsa Import(string text)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(text), out _);
            if (key.KeySize != 256)
                throw new CryptographicException("A P-256 key is required.");
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static string[] ReadOfficialKeys()
    {
        using var stream = typeof(ModuleSignature).Assembly.GetManifestResourceStream(ResourceName)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith('#')).ToArray();
    }
}
