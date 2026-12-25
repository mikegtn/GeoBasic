#:property PublishAot=false
#:property Nullable=enable

// Signs modules for the GeoBasic module repository. Run it with the .NET 10 SDK:
//
//     dotnet run repository/sign.cs -- new-key       creates the publisher's key, once
//     dotnet run repository/sign.cs -- public-key    prints the public half of the key
//     dotnet run repository/sign.cs -- sign          signs every new or changed module
//
// Options: --key FILE for another private key file, and --modules FOLDER for another folder of modules.
// The private key is encrypted with a passphrase and stays on the publisher's computer. Never commit or share it.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

const int Iterations = 600_000;
string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
string keyPath = Path.Combine(home, ".geobasic", "module-signing-key.pem");
string modulesPath = Path.Combine("repository", "modules");
string? command = null;

try
{
    for (int index = 0; index < args.Length; index++)
    {
        if (args[index] == "--key" && index + 1 < args.Length)
            keyPath = Path.GetFullPath(args[++index]);
        else if (args[index] == "--modules" && index + 1 < args.Length)
            modulesPath = args[++index];
        else if (command is null)
            command = args[index];
        else
            throw new InvalidOperationException($"Unexpected argument '{args[index]}'.");
    }

    switch (command)
    {
        case "new-key":
            CreateKey();
            return 0;
        case "public-key":
            using (var key = OpenKey())
                Console.WriteLine(PublicKey(key));
            return 0;
        case "sign":
            SignModules();
            return 0;
        default:
            throw new InvalidOperationException("Use new-key, public-key or sign.");
    }
}
catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or
    CryptographicException or JsonException or KeyNotFoundException)
{
    Console.Error.WriteLine("error: " + error.Message);
    return 1;
}

void CreateKey()
{
    if (File.Exists(keyPath))
        throw new InvalidOperationException($"{keyPath} already exists. Modules signed with a different key cannot be installed, so it was not replaced.");
    string passphrase = ReadPassphrase("Choose a passphrase of at least 12 characters: ");
    if (passphrase.Length < 12)
        throw new InvalidOperationException("The passphrase must have at least 12 characters.");
    if (ReadPassphrase("Enter it again: ") != passphrase)
        throw new InvalidOperationException("The passphrases are different. No key was created.");

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    string pem = key.ExportEncryptedPkcs8PrivateKeyPem(passphrase,
        new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, Iterations));
    string folder = Path.GetDirectoryName(keyPath)!;
    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
    if (OperatingSystem.IsWindows())
        Directory.CreateDirectory(folder);
    else
    {
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    }
    using (var stream = new FileStream(keyPath, options))
        stream.Write(Encoding.ASCII.GetBytes(pem + "\n"));

    Console.WriteLine($"Private key: {keyPath}");
    Console.WriteLine("Keep a copy of this file and its passphrase somewhere safe. If you lose either, you need a new key and a new GeoBasic release.");
    Console.WriteLine();
    Console.WriteLine("Public key, which is safe to share:");
    Console.WriteLine(PublicKey(key));
}

void SignModules()
{
    if (!Directory.Exists(modulesPath))
        throw new InvalidOperationException($"There is no folder at {Path.GetFullPath(modulesPath)}. Run this from the GeoBasic repository, or add --modules.");
    var modules = Directory.GetDirectories(modulesPath).Where(folder => !Path.GetFileName(folder).StartsWith('.'))
        .Order(StringComparer.Ordinal).Select(folder =>
        {
            string name = Path.GetFileName(folder);
            using var details = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "module.json")));
            string version = details.RootElement.GetProperty("version").GetString()
                ?? throw new InvalidOperationException($"{name}: module.json has no version.");
            string digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, name + ".bas"))));
            // GeoBasic builds the same text in ModuleSignature.Statement.
            byte[] statement = Encoding.UTF8.GetBytes($"GeoBasic module 1\n{name}\n{version}\n{digest}\n");
            return (Name: name, Version: version, Statement: statement, Path: Path.Combine(folder, "module.sig"));
        }).ToArray();
    if (modules.Length == 0)
    {
        Console.WriteLine("There are no modules to sign.");
        return;
    }

    using var key = OpenKey();
    int signed = 0;
    foreach (var module in modules)
    {
        if (IsSigned(key, module.Path, module.Statement))
            continue;
        byte[] signature = key.SignData(module.Statement, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        File.WriteAllText(module.Path, Convert.ToBase64String(signature) + "\n");
        Console.WriteLine($"Signed {module.Name} {module.Version}");
        signed++;
    }
    Console.WriteLine(signed == 0 ? "Every module is already signed." : "Commit each module.sig file with its module.");
}

static bool IsSigned(ECDsa key, string path, byte[] statement)
{
    var signature = new byte[64];
    return File.Exists(path) && Convert.TryFromBase64String(File.ReadAllText(path).Trim(), signature, out int length) &&
        length == signature.Length &&
        key.VerifyData(statement, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
}

ECDsa OpenKey()
{
    if (!File.Exists(keyPath))
        throw new InvalidOperationException($"There is no key at {keyPath}. Create one with new-key.");
    string pem = File.ReadAllText(keyPath);
    var key = ECDsa.Create();
    try
    {
        key.ImportFromEncryptedPem(pem, ReadPassphrase("Passphrase: "));
        return key;
    }
    catch (Exception error) when (error is CryptographicException or ArgumentException)
    {
        key.Dispose();
        throw new InvalidOperationException("The key could not be opened. Check the passphrase.", error);
    }
}

static string PublicKey(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

static string ReadPassphrase(string prompt)
{
    if (Console.IsInputRedirected)
        return Console.ReadLine() ?? "";
    Console.Error.Write(prompt);
    var text = new StringBuilder();
    while (true)
    {
        var pressed = Console.ReadKey(intercept: true);
        if (pressed.Key == ConsoleKey.Enter)
        {
            Console.Error.WriteLine();
            return text.ToString();
        }
        if (pressed.Key == ConsoleKey.Backspace)
            text.Length = Math.Max(0, text.Length - 1);
        else if (!char.IsControl(pressed.KeyChar))
            text.Append(pressed.KeyChar);
    }
}
