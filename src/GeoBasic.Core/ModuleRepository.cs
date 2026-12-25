using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GeoBasic.Core;

/// <summary>A module that another module imports, with the version it was checked against.</summary>
public sealed record RepositoryDependency(string Name, string Version);

/// <summary>A module in the online repository. GeoBasic is the language version it was checked with.</summary>
public sealed record RepositoryModule(string Name, string Version, string Description, string GeoBasic,
    string Source, long Size, string Sha256, string Signature, IReadOnlyList<RepositoryDependency> Dependencies);

/// <summary>An installed module with a newer version in the repository.</summary>
public sealed record ModuleUpdate(string Name, string Installed, string Available);

/// <summary>The result of comparing installed modules with the repository.</summary>
public sealed record ModuleUpdateCheck(IReadOnlyList<ModuleUpdate> Updates, int Checked,
    IReadOnlyList<string> NotInRepository, IReadOnlyList<string> InstalledFromFile);

/// <summary>The module version now in the store. Changed is false when it was already the latest.</summary>
public sealed record ModuleInstallation(string Name, string Version, string Path, bool Changed);

/// <summary>Explains a repository operation that did not complete and, where possible, how to fix it.</summary>
public sealed class ModuleRepositoryException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Finds modules in the online repository and installs them from source. Each module must have its publisher's
/// signature and match its SHA-256 checksum. The running GeoBasic version compiles it before it enters the module store.
/// </summary>
public static partial class ModuleRepository
{
    private const string OverrideVariable = "GEOBASIC_MODULE_REPOSITORY";
    private const string KeyVariable = "GEOBASIC_MODULE_REPOSITORY_KEY";
    private const string DefaultAddress = "https://modules.geoshade.uk/";
    private const string Releases = "https://github.com/mikegtn/GeoBasic/releases";
    private const string Issues = "https://github.com/mikegtn/GeoBasic/issues";
    private const string CatalogueFile = "modules.json";
    private const int CatalogueFormat = 1;
    private const int CatalogueLimit = 16 * 1024 * 1024;
    private const int SourceLimit = 4 * 1024 * 1024;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private sealed record Catalogue(Uri Address, IReadOnlyDictionary<string, RepositoryModule> Modules);

    private static string LanguageVersion => typeof(ModuleRepository).Assembly.GetName().Version!.ToString(3);

    public static Uri Address
    {
        get
        {
            string? configured = Environment.GetEnvironmentVariable(OverrideVariable);
            if (string.IsNullOrWhiteSpace(configured))
                return new Uri(DefaultAddress);

            // Modules are executable code, so plain HTTP is limited to a repository on this computer.
            if (!Uri.TryCreate(configured.Trim(), UriKind.Absolute, out var address) ||
                !(address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp && address.IsLoopback) ||
                address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
                throw new ModuleRepositoryException(
                    $"{OverrideVariable} must be an HTTPS address, or an HTTP address on this computer.");
            return address.AbsolutePath.EndsWith('/') ? address : new Uri(address.AbsoluteUri + "/");
        }
    }

    /// <summary>Finds modules by name. The pattern can contain the wildcards * and ?.</summary>
    public static IReadOnlyList<RepositoryModule> Search(string pattern)
    {
        var name = ModuleNamePattern.Parse(pattern);
        return name.Select(ReadCatalogue().Modules.Values, module => module.Name).ToArray();
    }

    /// <summary>Compares every module installed from the repository with the version it now holds.</summary>
    public static ModuleUpdateCheck FindUpdates()
    {
        var updates = new List<ModuleUpdate>();
        var missing = new List<string>();
        var files = new List<string>();
        var origins = new List<ModuleOrigin>();
        foreach (var name in ModuleStore.InstalledNames())
        {
            if (ModuleStore.Origin(name) is { } origin)
                origins.Add(origin);
            else
                files.Add(name);
        }
        if (origins.Count != 0)
        {
            var catalogue = ReadCatalogue();
            foreach (var origin in origins)
            {
                if (!catalogue.Modules.TryGetValue(origin.Name, out var module))
                    missing.Add(origin.Name);
                else if (IsNewer(module.Version, origin.Version))
                    updates.Add(new ModuleUpdate(module.Name, origin.Version, module.Version));
            }
        }
        return new ModuleUpdateCheck(updates, origins.Count, missing, files);
    }

    /// <summary>Installs the latest version of a module that is not yet in the store.</summary>
    /// <param name="compile">Compiles a source file to a bytecode file.</param>
    public static ModuleInstallation Install(string name, Action<string, string> compile)
    {
        CheckName(name);
        if (ModuleStore.IsInstalled(name))
            throw new ModuleRepositoryException(ModuleStore.Origin(name) is { } origin
                ? $"Module '{origin.Name}' {origin.Version} is already installed." +
                    Fix("To check for a newer version, run:", $"update-module {origin.Name}")
                : FromFile(name));

        var catalogue = ReadCatalogue();
        if (!catalogue.Modules.TryGetValue(name, out var module))
            throw new ModuleRepositoryException($"There is no module named '{name}' in the repository at {catalogue.Address}" +
                Fix("To list every module, run:", "search-module \"*\""));
        return Write(catalogue, module, update: false, compile);
    }

    /// <summary>Replaces an installed module if the repository has a newer version.</summary>
    /// <param name="compile">Compiles a source file to a bytecode file.</param>
    public static ModuleInstallation Update(string name, Action<string, string> compile)
    {
        CheckName(name);
        if (!ModuleStore.IsInstalled(name))
            throw new ModuleRepositoryException($"Module '{name}' is not installed." +
                Fix("To install it, run:", $"install-module {name}"));
        if (ModuleStore.Origin(name) is not { } origin)
            throw new ModuleRepositoryException(FromFile(name));

        var catalogue = ReadCatalogue();
        if (!catalogue.Modules.TryGetValue(name, out var module))
            throw new ModuleRepositoryException(
                $"Module '{origin.Name}' is no longer in the repository at {catalogue.Address} Version {origin.Version} stays installed.");
        if (!IsNewer(module.Version, origin.Version))
            return new ModuleInstallation(origin.Name, origin.Version,
                ModuleStore.Resolve(name, default, null)!, Changed: false);
        return Write(catalogue, module, update: true, compile);
    }

    private static ModuleInstallation Write(Catalogue catalogue, RepositoryModule module, bool update,
        Action<string, string> compile)
    {
        string command = $"{(update ? "update-module" : "install-module")} {module.Name}";
        var missing = MissingDependencies(catalogue, module);
        if (missing.Count != 0)
            throw new ModuleRepositoryException(
                $"{module.Name} {module.Version} needs {Plural(missing.Count, "a module that is", "modules that are")} not installed: " +
                string.Join(", ", missing) + "." +
                Fix("To fix this, run:", [.. missing.Select(name => $"install-module {name}"), command]));

        // The signature covers the checksum, so check it before using the checksum to judge the download.
        if (!ModuleSignature.IsValid(module, TrustedKeys()))
            throw new ModuleRepositoryException(
                $"{module.Name} {module.Version} was not installed, because it does not have a valid signature from its publisher.\n" +
                $"Someone else may have changed the repository. Do not install this module from another source. Report it at {Issues}");
        byte[] source = Download(new Uri(catalogue.Address, module.Source), SourceLimit);
        if (source.Length != module.Size || Convert.ToHexStringLower(SHA256.HashData(source)) != module.Sha256)
            throw new ModuleRepositoryException(
                $"{module.Name} {module.Version} was not installed, because the download does not match its SHA-256 checksum.\n" +
                $"Try again in ten minutes. If it still fails, report it at {Issues}");

        try
        {
            string path = ModuleStore.WriteSource(module, source, catalogue.Address.AbsoluteUri, update, compile);
            return new ModuleInstallation(module.Name, module.Version, path, Changed: true);
        }
        catch (DependentModuleException error)
        {
            throw new ModuleRepositoryException(DependentFailure(catalogue, module, command, error), error);
        }
        catch (BasicException error)
        {
            throw new ModuleRepositoryException(CompileFailure(module, command, error), error);
        }
    }

    // Another repository can have its own publisher. The official one accepts only the keys built into GeoBasic.
    private static IReadOnlyList<string> TrustedKeys()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OverrideVariable)) &&
            Environment.GetEnvironmentVariable(KeyVariable)?.Trim() is { Length: > 0 } key)
            return ModuleSignature.IsKey(key) ? [key]
                : throw new ModuleRepositoryException($"{KeyVariable} must be a public key printed by repository/sign.cs.");
        return ModuleSignature.OfficialKeys.Count != 0 ? ModuleSignature.OfficialKeys
            : throw new ModuleRepositoryException("This development build of GeoBasic has no publisher's key, so it cannot install modules by name.");
    }

    // Lists modules in the order that they need to be installed.
    private static List<string> MissingDependencies(Catalogue catalogue, RepositoryModule module)
    {
        var missing = new List<string>();
        var visited = new HashSet<string>(Names) { module.Name };
        Visit(module);
        return missing;

        void Visit(RepositoryModule importer)
        {
            foreach (var dependency in importer.Dependencies)
            {
                if (!visited.Add(dependency.Name) || ModuleStore.Resolve(dependency.Name, default, null) is not null)
                    continue;
                if (catalogue.Modules.TryGetValue(dependency.Name, out var entry))
                    Visit(entry);
                missing.Add(dependency.Name);
            }
        }
    }

    private static string CompileFailure(RepositoryModule module, string command, BasicException error)
    {
        var message = new StringBuilder($"{module.Name} {module.Version} does not compile with GeoBasic {LanguageVersion}, so it was not installed.\n");
        message.Append("  ").Append(Location(error)).Append(error.Message);

        bool explained = false;
        if (IsNewer(module.GeoBasic, LanguageVersion))
        {
            message.Append($"\nThe module was checked with GeoBasic {module.GeoBasic}. Install that version or later from {Releases}" +
                Fix("Then run:", command));
            explained = true;
        }
        foreach (var dependency in module.Dependencies)
        {
            if (ModuleStore.Origin(dependency.Name) is not { } installed)
            {
                message.Append($"\nThe module was checked with {dependency.Name} {dependency.Version}, but your {dependency.Name} was installed from a file." +
                    Fix("To use the repository's version, run:",
                        $"remove-module {dependency.Name}", $"install-module {dependency.Name}", command));
                explained = true;
            }
            else if (IsNewer(dependency.Version, installed.Version))
            {
                message.Append($"\nThe module was checked with {dependency.Name} {dependency.Version}, and you have {installed.Version}." +
                    Fix("To fix this, run:", $"update-module {dependency.Name}", command));
                explained = true;
            }
        }
        if (!explained)
            message.Append($"\nThe module was checked with GeoBasic {module.GeoBasic}, so the module itself needs a fix. Report it at {Issues}");
        return message.ToString();
    }

    private static string DependentFailure(Catalogue catalogue, RepositoryModule module, string command, DependentModuleException error)
    {
        string dependent = error.Dependent;
        string message = $"{module.Name} {module.Version} was not installed, because {dependent} would stop working with it.\n  {error.Message}";
        return ModuleStore.Origin(dependent) is not null && catalogue.Modules.ContainsKey(dependent)
            ? message + Fix("To move both to their latest versions, run:",
                $"remove-module {dependent}", command, $"install-module {dependent}")
            : message + $"\n{dependent} was installed from a file. Remove it, then compile and install a version that works with " +
                $"{module.Name} {module.Version}." + Fix("To remove it and continue, run:", $"remove-module {dependent}", command);
    }

    private static string FromFile(string name) =>
        $"Module '{name}' was installed from a file, so its version is not known." +
        Fix("To use the repository's version, run:", $"remove-module {name}", $"install-module {name}");

    private static string Fix(string introduction, params string[] commands) =>
        $"\n{introduction}" + string.Concat(commands.Select(command => $"\n  geobasic {command}"));

    private static string Location(BasicException error) => error.Span.Line == 0 ? ""
        : $"{Path.GetFileName(error.Span.SourceName)}:{error.Span.Line}:{error.Span.Column}: ";

    private static string Plural(int count, string one, string many) => count == 1 ? one : many;

    private static void CheckName(string name)
    {
        if (OptionalLibraryModules.IsModule(name))
            throw new ModuleRepositoryException($"Module '{name}' is part of GeoBasic. Programs can import it without installing it.");
        try
        {
            ModuleStore.ValidateCustomName(name);
        }
        catch (BasicException error)
        {
            throw new ModuleRepositoryException($"'{name}' is not a module name. {error.Message}", error);
        }
    }

    private static bool IsNewer(string version, string than) => Version.Parse(version) > Version.Parse(than);

    private static Catalogue ReadCatalogue()
    {
        var address = Address;
        byte[] content = Download(new Uri(address, CatalogueFile), CatalogueLimit);
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.GetProperty("format").GetInt32() > CatalogueFormat)
                throw new ModuleRepositoryException(
                    $"The module repository at {address} needs a newer version of GeoBasic. Install it from {Releases}");

            var modules = new Dictionary<string, RepositoryModule>(Names);
            foreach (var module in document.RootElement.GetProperty("modules").Deserialize<RepositoryModule?[]>(JsonOptions) ?? [])
            {
                if (module is null || module.Dependencies.Contains(null!))
                    throw new InvalidDataException("A catalogue entry is missing.");
                CheckEntry(address, module);
                modules.Add(module.Name, module with { Description = SingleLine(module.Description) });
            }
            return new Catalogue(address, modules);
        }
        catch (Exception error) when (error is JsonException or BasicException or InvalidDataException or
            InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
        {
            throw new ModuleRepositoryException($"The module repository at {address} has a catalogue that GeoBasic cannot read.", error);
        }
    }

    // Names, versions and paths become file names in the store, so check them before use.
    private static void CheckEntry(Uri address, RepositoryModule module)
    {
        ModuleStore.ValidateCustomName(module.Name);
        foreach (var dependency in module.Dependencies)
            ModuleStore.ValidateCustomName(dependency.Name);
        if (!module.Dependencies.Select(dependency => dependency.Version).Append(module.Version).Append(module.GeoBasic)
                .All(version => VersionPattern().IsMatch(version)) ||
            !DigestPattern().IsMatch(module.Sha256) || module.Size is < 1 or > SourceLimit ||
            !address.IsBaseOf(new Uri(address, module.Source)))
            throw new InvalidDataException($"Invalid catalogue entry '{module.Name}'.");
    }

    private static byte[] Download(Uri address, int limit)
    {
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = limit
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GeoBasic/" + LanguageVersion);
        try
        {
            using var response = client.GetAsync(address).GetAwaiter().GetResult();
            if (response.StatusCode != HttpStatusCode.OK)
                throw new ModuleRepositoryException($"The module repository returned HTTP {(int)response.StatusCode} for {address}\n" +
                    "If the repository has just been updated, try again in ten minutes.");
            return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        }
        catch (HttpRequestException error)
        {
            throw new ModuleRepositoryException($"Cannot read {address}\n  {SingleLine(error.Message)}\n" +
                "Check your internet connection, then try again.", error);
        }
        catch (OperationCanceledException error)
        {
            throw new ModuleRepositoryException($"No answer from {address} within 30 seconds. Try again later.", error);
        }
    }

    // Descriptions are shown in a terminal, where control and formatting characters can alter other output.
    private static string SingleLine(string text) => string.Concat(text.EnumerateRunes().Select(rune =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? " " : rune.ToString()));

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,5})(\.(0|[1-9][0-9]{0,5})){2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DigestPattern();
}
