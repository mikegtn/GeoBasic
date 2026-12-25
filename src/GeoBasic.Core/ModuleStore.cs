using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text.Json;

namespace GeoBasic.Core;

/// <summary>A module's identity, location and validation status. Version is known for modules from the repository.</summary>
public sealed record InstalledModule(string Name, string? Path, long? Size, DateTime? ModifiedUtc,
    string Kind, string? Error = null, string? Version = null);

/// <summary>Records which repository version an installed module was compiled from.</summary>
internal sealed record ModuleOrigin(string Name, string Version, string Repository, string SourceSha256, string CompiledSha256);

/// <summary>Reports an installed module that a change to the store would break.</summary>
internal sealed class DependentModuleException(string dependent, SourceSpan span, string message) : BasicException(span, message)
{
    internal string Dependent { get; } = dependent;
}

/// <summary>Manages the shared, per-user store of compiled GeoBasic modules.</summary>
public static class ModuleStore
{
    private const string OverrideVariable = "GEOBASIC_MODULE_STORE";
    private const string OriginFileName = "installed.json";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly EnumerationOptions ModuleFileOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false
    };
    internal static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string DirectoryPath
    {
        get
        {
            string? configured = Environment.GetEnvironmentVariable(OverrideVariable);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                if (!Path.IsPathFullyQualified(configured))
                    throw new ArgumentException($"{OverrideVariable} must be an absolute directory path.");
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
            }

            if (OperatingSystem.IsWindows())
                return Path.Combine(RequireUserFolder(Environment.SpecialFolder.LocalApplicationData),
                    "GeoBasic", "modules");

            string? dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            string home = !string.IsNullOrWhiteSpace(dataHome) && Path.IsPathFullyQualified(dataHome)
                ? dataHome
                : Path.Combine(RequireUserFolder(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.GetFullPath(Path.Combine(home, "geobasic", "modules"));
        }
    }

    private static string RequireUserFolder(Environment.SpecialFolder folder)
    {
        string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(path))
            throw new IOException($"Cannot determine the user's module store directory. Set {OverrideVariable} to an absolute path.");
        return Path.GetFullPath(path);
    }

    public static IReadOnlyList<string> SearchDirectories => Array.AsReadOnly(new[]
    {
        DirectoryPath,
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "modules"))
    }.Distinct(Paths).ToArray());

    public static IReadOnlyList<string> BundledNames => OptionalLibraryModules.Names;

    /// <summary>Installs a new compiled module. Existing names require Update.</summary>
    public static string Install(string path) => WriteModule(path, update: false);

    /// <summary>Replaces an existing compiled module after validating its dependencies.</summary>
    public static string Update(string path) => WriteModule(path, update: true);

    /// <summary>Removes an installed module provided that currently valid modules can still load.</summary>
    public static string Remove(string name)
    {
        ValidateName(name);
        EnsureCustomName(name);
        string directory = DirectoryPath;
        using var storeLock = AcquireLock(directory);
        string destination = FindInstalled(directory, name)
            ?? throw new BasicException(default, $"Module '{name}' is not installed.");
        EnsureRegularFile(destination);
        var change = new ModuleStoreChange(destination, null);
        ValidateDependents(change);
        File.Delete(destination);
        DeleteDirectory(SourceDirectory(name));
        return destination;
    }

    /// <summary>Lists installed, packaged and bundled modules without executing their code.</summary>
    public static IReadOnlyList<InstalledModule> Query()
    {
        Directory.CreateDirectory(DirectoryPath);
        var result = new List<InstalledModule>();
        foreach (var directory in SearchDirectories)
        {
            string kind = Paths.Equals(directory, DirectoryPath) ? "installed" : "packaged";
            var paths = EnumerateCompiled(directory).ToArray();
            foreach (var group in paths.GroupBy(Path.GetFileNameWithoutExtension, Names).OrderBy(item => item.Key, Names))
            {
                var entries = group.ToArray();
                foreach (var path in entries)
                    result.Add(Inspect(path, kind, entries.Length > 1));
            }
        }

        result.AddRange(BundledNames.OrderBy(name => name, Names)
            .Select(name => new InstalledModule(name, null, null, null, "bundled")));
        return result.AsReadOnly();
    }

    // Local source and compiled files retain precedence over the central store.
    internal static string? Resolve(string name, SourceSpan span, ModuleStoreChange? change)
    {
        if (OptionalLibraryModules.IsModule(name))
            return null;
        foreach (var directory in SearchDirectories)
        {
            var matches = FindMatches(directory, name + ".blc", change);
            if (matches.Length > 1)
                throw new BasicException(span,
                    $"Cannot import module '{name}': more than one file matches '{name}.blc' in '{directory}'.");
            if (matches.Length == 1)
            {
                // Do not follow links or junctions masquerading as managed module files.
                if (change is null || !change.Matches(matches[0]))
                    EnsureRegularFile(matches[0]);
                return matches[0];
            }
        }
        return null;
    }

    internal static string[] FindMatches(string directory, string filename, ModuleStoreChange? change)
    {
        var matches = EnumerateFiles(directory, (ref FileSystemEntry entry) =>
            entry.FileName.Equals(filename.AsSpan(), StringComparison.OrdinalIgnoreCase));
        if (change is not null)
        {
            matches = matches.Where(path => !change.Matches(path));
            if (change.StagingPath is not null && Paths.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
                    Path.GetDirectoryName(change.DestinationPath)) &&
                Names.Equals(Path.GetFileName(change.DestinationPath), filename))
                matches = matches.Append(change.DestinationPath);
        }
        return matches.Take(2).ToArray();
    }

    /// <summary>Lists the names in the writable store without validating the modules.</summary>
    internal static IReadOnlyList<string> InstalledNames() => EnumerateCompiled(DirectoryPath)
        .Select(path => Path.GetFileNameWithoutExtension(path)).Order(Names).ToArray();

    internal static bool IsInstalled(string name) => FindInstalled(DirectoryPath, name) is not null;

    /// <summary>Identifies the repository version of an installed module, or returns null for a module from a file.</summary>
    internal static ModuleOrigin? Origin(string name)
    {
        try
        {
            string record = Path.Combine(SourceDirectory(name), OriginFileName);
            if (FindInstalled(DirectoryPath, name) is not { } installed || !File.Exists(record))
                return null;
            var origin = JsonSerializer.Deserialize<ModuleOrigin>(File.ReadAllBytes(record));
            // An earlier GeoBasic version can replace the compiled module without changing this record.
            return origin?.CompiledSha256 == Digest(installed) ? origin : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Compiles repository source in the store and installs the result. The source stays beside its record,
    /// so that error locations and the debugger can refer to it.
    /// </summary>
    internal static string WriteSource(RepositoryModule module, byte[] source, string repository, bool update,
        Action<string, string> compile)
    {
        ValidateCustomName(module.Name);
        using var storeLock = AcquireLock(DirectoryPath);
        string directory = SourceDirectory(module.Name);
        string versionDirectory = Path.Combine(directory, module.Version);
        string sourcePath = Path.Combine(versionDirectory, module.Name + ".bas");
        string compiled = Path.ChangeExtension(sourcePath, ".blc");
        bool installed = false;
        try
        {
            Directory.CreateDirectory(versionDirectory);
            File.WriteAllBytes(sourcePath, source);
            compile(sourcePath, compiled);
            string destination = WriteLocked(compiled, update, module.Name);
            installed = true;
            var origin = new ModuleOrigin(module.Name, module.Version, repository, module.Sha256, Digest(destination));
            File.WriteAllBytes(Path.Combine(directory, OriginFileName), JsonSerializer.SerializeToUtf8Bytes(origin));
            return destination;
        }
        finally
        {
            if (installed)
            {
                Discard(() => File.Delete(compiled));
                foreach (var previous in Directory.GetDirectories(directory).Where(path => !Paths.Equals(path, versionDirectory)))
                    DeleteDirectory(previous);
            }
            else
                DeleteDirectory(update ? versionDirectory : directory);
        }
    }

    private static string SourceDirectory(string name) =>
        Path.Combine(DirectoryPath, "sources", name.ToLowerInvariant());

    private static void DeleteDirectory(string path) => Discard(() =>
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    });

    // Retained source is not needed to import a module. An open editor must not fail an update or removal.
    private static void Discard(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Digest(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static string WriteModule(string source, bool update)
    {
        string sourcePath = Path.GetFullPath(source);
        if (!Names.Equals(Path.GetExtension(sourcePath), ".blc"))
            throw new ArgumentException("A compiled .blc module file is required.", nameof(source));

        using var storeLock = AcquireLock(DirectoryPath);
        string destination = WriteLocked(sourcePath, update);
        DeleteDirectory(SourceDirectory(Path.GetFileNameWithoutExtension(destination)));
        return destination;
    }

    // The caller holds the store lock.
    private static string WriteLocked(string sourcePath, bool update, string? expectedName = null)
    {
        string directory = DirectoryPath;
        string staging = Path.Combine(directory, $".geobasic-{Guid.NewGuid():N}.tmp");
        try
        {
            // Validate the exact bytes that will be published, including if the source is edited concurrently.
            File.Copy(sourcePath, staging, overwrite: false);
            EnsureRegularFile(staging);
            BytecodeArtifact artifact;
            try
            {
                artifact = BytecodeFile.Read(staging);
            }
            catch (BasicException error)
            {
                throw new BasicException(error.Span with { SourceName = sourcePath }, error.Message);
            }
            if (artifact.Kind != BytecodeArtifactKind.Module || artifact.Syntax.ModuleName is null)
                throw new BasicException(new SourceSpan(1, 1) { SourceName = sourcePath },
                    "Module installation requires a compiled named module, not a program.");
            string name = artifact.Syntax.ModuleName;
            ValidateCustomName(name);
            if (expectedName is not null && !Names.Equals(name, expectedName))
                throw new BasicException(new SourceSpan(1, 1) { SourceName = sourcePath },
                    $"Expected a module named '{expectedName}', but the source declares '{name}'.");

            string? existing = FindInstalled(directory, name);
            if (update && existing is null)
                throw new BasicException(default, $"Module '{name}' is not installed. Use install-module first.");
            if (!update && existing is not null)
                throw new BasicException(default, $"Module '{name}' is already installed. Use update-module to replace it.");
            if (existing is not null)
                EnsureRegularFile(existing);

            string destination = existing ?? Path.Combine(directory, name + ".blc");
            var change = new ModuleStoreChange(destination, staging);
            // The proposed path is used for imports so a source-side dependency cannot make an
            // otherwise unusable installed module pass validation.
            BasicEngine.ValidateModule(artifact, destination, new ModuleLoader(change));
            ValidateDependents(change);

            Publish(staging, destination, update);
            return destination;
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }
    }

    private static void Publish(string staging, string destination, bool update)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                File.Move(staging, destination, overwrite: update);
                return;
            }
            // Windows can temporarily refuse to replace a file that another process is reading,
            // even with delete sharing. Retry the atomic rename while the validated candidate
            // remains intact. The installed version is never removed first.
            catch (Exception error) when (OperatingSystem.IsWindows() && update &&
                error is (IOException or UnauthorizedAccessException) &&
                (error.HResult & 0xFFFF) is 5 or 32 or 33 &&
                elapsed.Elapsed < TimeSpan.FromSeconds(5))
            {
                Thread.Sleep(25);
            }
        }
    }

    private static void ValidateDependents(ModuleStoreChange change)
    {
        // Validate the new resolution of every currently working module. An unrelated pre-existing
        // broken entry does not prevent recovery or removal of that entry.
        foreach (var path in SearchDirectories.SelectMany(EnumerateCompiled).Where(path => !change.Matches(path)))
        {
            BytecodeArtifact artifact;
            try
            {
                artifact = ReadManagedModule(path);
                BasicEngine.ValidateModule(artifact, path, new ModuleLoader());
            }
            catch (Exception error) when (IsValidationError(error))
            {
                continue;
            }

            try
            {
                // Validation rewrites metadata, so use a fresh copy for the proposed graph.
                artifact = ReadManagedModule(path);
                BasicEngine.ValidateModule(artifact, path, new ModuleLoader(change));
            }
            catch (Exception error) when (IsValidationError(error))
            {
                string dependent = Path.GetFileNameWithoutExtension(path);
                throw new DependentModuleException(dependent, new SourceSpan(1, 1) { SourceName = change.DestinationPath },
                    $"The change would make module '{dependent}' invalid: {error.Message}");
            }
        }
    }

    private static InstalledModule Inspect(string path, string kind, bool ambiguous)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        long? size = null;
        DateTime? modified = null;
        try
        {
            var info = new FileInfo(path);
            size = info.Length;
            modified = info.LastWriteTimeUtc;
            if (ambiguous)
                throw new BasicException(default, $"More than one file matches module '{name}' in this directory.");
            var artifact = ReadManagedModule(path);
            name = artifact.Syntax.ModuleName!;
            BasicEngine.ValidateModule(artifact, path, new ModuleLoader());
            return new InstalledModule(name, path, size, modified, kind,
                Version: kind == "installed" ? Origin(name)?.Version : null);
        }
        catch (Exception error) when (IsValidationError(error))
        {
            return new InstalledModule(name, path, size, modified, kind, error.Message);
        }
    }

    private static BytecodeArtifact ReadManagedModule(string path)
    {
        EnsureRegularFile(path);
        string name = Path.GetFileNameWithoutExtension(path);
        ValidateName(name);
        EnsureCustomName(name);
        var artifact = BytecodeFile.Read(path);
        if (artifact.Kind != BytecodeArtifactKind.Module || !Names.Equals(artifact.Syntax.ModuleName, name))
            throw new BasicException(default, $"The compiled file must declare a module named '{name}'.");
        return artifact;
    }

    private static IEnumerable<string> EnumerateCompiled(string directory) =>
        EnumerateFiles(directory, (ref FileSystemEntry entry) =>
            Path.GetExtension(entry.FileName).Equals(".blc".AsSpan(), StringComparison.OrdinalIgnoreCase));

    // Compare file-name spans before constructing paths. A workspace or module
    // store may contain many unrelated files, and case-sensitive filesystems
    // must still report every case-insensitive match.
    private static IEnumerable<string> EnumerateFiles(string directory, FileSystemEnumerable<string>.FindPredicate matches)
    {
        if (!Directory.Exists(directory))
            return Enumerable.Empty<string>();
        return new FileSystemEnumerable<string>(directory,
            static (ref FileSystemEntry entry) => Path.GetFullPath(entry.ToFullPath()), ModuleFileOptions)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && matches(ref entry)
        };
    }

    private static string? FindInstalled(string directory, string name)
    {
        var matches = FindMatches(directory, name + ".blc", null);
        if (matches.Length > 1)
            throw new BasicException(default, $"More than one file matches module '{name}' in the store.");
        return matches.SingleOrDefault();
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name) || !(char.IsLetter(name[0]) || name[0] == '_') ||
            name.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
            throw new BasicException(default, "Expected a GeoBasic module identifier.");

        // A bytecode file may contain arbitrary metadata even when its checksum is valid.
        Parser.Parse($"Module {name}\nEnd Module");
        string upper = name.ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL" ||
            upper.Length == 4 && upper[3] is >= '1' and <= '9' &&
            (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)))
            throw new BasicException(default, $"Module name '{name}' cannot be used as a portable file name.");
    }

    /// <summary>Checks that a module can be stored and imported under this name.</summary>
    internal static void ValidateCustomName(string name)
    {
        ValidateName(name);
        EnsureCustomName(name);
    }

    private static void EnsureCustomName(string name)
    {
        if (OptionalLibraryModules.IsModule(name))
            throw new BasicException(default, $"Module '{name}' is bundled with the GeoBasic runtime and cannot be managed in the store.");
    }

    private static void EnsureRegularFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new BasicException(new SourceSpan(1, 1) { SourceName = path }, "Managed modules must be regular files.");
    }

    private static bool IsValidationError(Exception error) =>
        error is BasicException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static FileStream AcquireLock(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ".module-store.lock");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
        }
    }
}

// A staged update is visible to validation through its intended destination, while the
// existing file remains untouched until that validation succeeds.
internal sealed record ModuleStoreChange(string DestinationPath, string? StagingPath)
{
    internal bool Matches(string path) => ModuleStore.Paths.Equals(DestinationPath, Path.GetFullPath(path));
}
