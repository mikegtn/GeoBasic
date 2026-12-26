using System.IO.Enumeration;
using System.Security.Cryptography;

namespace GeoBasic.Core;

/// <summary>Listing, copying, moving and deleting files and directories, with the paths and access rights they need.</summary>
internal static class FileSystemLibrary
{
    private sealed record Signature(string Result, params string[] Parameters);

    private static readonly Dictionary<string, Signature[]> Signatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ListFiles"] = [new("String[]", "String"), new("String[]", "String", "String"), new("String[]", "String", "String", "Boolean")],
        ["ListDirectories"] = [new("String[]", "String"), new("String[]", "String", "String"), new("String[]", "String", "String", "Boolean")],
        ["CopyFile"] = [new("Void", "String", "String"), new("Void", "String", "String", "Boolean")],
        ["CopyDirectory"] = [new("Void", "String", "String")],
        ["MoveFile"] = [new("Void", "String", "String"), new("Void", "String", "String", "Boolean")],
        ["MoveDirectory"] = [new("Void", "String", "String")],
        ["RenameFile"] = [new("String", "String", "String")],
        ["RenameDirectory"] = [new("String", "String", "String")],
        ["ReplaceFile"] = [new("Void", "String", "String")],
        ["DeleteFile"] = [new("Void", "String")],
        ["DeleteDirectory"] = [new("Void", "String"), new("Void", "String", "Boolean")],
        ["CreateTempFile"] = [new("String"), new("String", "String")],
        ["CreateTempDirectory"] = [new("String"), new("String", "String")],
        ["DateCreated"] = [new("DateTime", "String")],
        ["DateModified"] = [new("DateTime", "String")],
        ["Readable"] = [new("Boolean", "String"), new("Void", "String", "Boolean")],
        ["Writable"] = [new("Boolean", "String"), new("Void", "String", "Boolean")],
        ["JoinPath"] = [new("String", "String", "String")],
        ["FileName"] = [new("String", "String")],
        ["FileExtension"] = [new("String", "String")],
        ["ParentDirectory"] = [new("String", "String")],
        ["CurrentDirectory"] = [new("String")],
        ["HomeDirectory"] = [new("String")],
        ["DocumentsDirectory"] = [new("String")],
        ["AppDataDirectory"] = [new("String")],
        ["TempDirectory"] = [new("String")],
        // The execution running the program carries this out.
        ["StopWatching"] = [new("Void", "String")]
    };

    internal static bool IsBuiltIn(string name) => Signatures.ContainsKey(name) || IsWatch(name);

    /// <summary>Watch names a handler, so it is bound as a statement and never called as an ordinary routine.</summary>
    internal static bool IsWatch(string name) => name.Equals("Watch", StringComparison.OrdinalIgnoreCase);

    // Routines that only work on the text of a path, or report where a directory is, do not touch any file.
    internal static bool IsExternalOperation(string operation) => IsBuiltIn(operation) && operation is not
        ("JOINPATH" or "FILENAME" or "FILEEXTENSION" or "PARENTDIRECTORY" or "CURRENTDIRECTORY" or "HOMEDIRECTORY" or
        "DOCUMENTSDIRECTORY" or "APPDATADIRECTORY" or "TEMPDIRECTORY");

    internal static string CheckCall(string name, IReadOnlyList<string> argumentTypes, SourceSpan span)
    {
        if (IsWatch(name))
            throw new BasicException(span, "Watch is a statement which takes a path and a handler, then optionally a timeout and True to include subdirectories.");
        var signatures = Signatures[name];
        var signature = signatures.FirstOrDefault(candidate => candidate.Parameters.Length == argumentTypes.Count) ??
            throw new BasicException(span, $"'{name}' expects {string.Join(" or ", signatures.Select(candidate => candidate.Parameters.Length))} arguments, but received {argumentTypes.Count}.");
        for (int index = 0; index < argumentTypes.Count; index++)
            if (signature.Parameters[index] != argumentTypes[index])
                throw new BasicException(span, $"'{name}' expects {signature.Parameters[index]} for argument {index + 1}, but received {argumentTypes[index]}." + OptionalValues.Advice(signature.Parameters[index], argumentTypes[index]));
        return signature.Result;
    }

    internal static object? Invoke(string name, IReadOnlyList<object?> args, SourceSpan span)
    {
        string Text(int index) => (string)args[index]!;
        bool Option(int index) => args.Count > index && (bool)args[index]!;

        switch (name.ToUpperInvariant())
        {
            case "LISTFILES": return List(Text(0), args.Count > 1 ? Text(1) : "*", Option(2), directories: false, span);
            case "LISTDIRECTORIES": return List(Text(0), args.Count > 1 ? Text(1) : "*", Option(2), directories: true, span);
            case "COPYFILE": CopyFile(Text(0), Text(1), Option(2)); return null;
            case "COPYDIRECTORY": CopyDirectory(Text(0), Text(1)); return null;
            case "MOVEFILE": MoveFile(Text(0), Text(1), Option(2)); return null;
            case "MOVEDIRECTORY": MoveDirectory(ExistingDirectory(Text(0)), ChangeablePath(Text(1))); return null;
            case "RENAMEFILE": return Rename(ExistingFile(Text(0)), Text(1), directory: false);
            case "RENAMEDIRECTORY": return Rename(ExistingDirectory(Text(0)), Text(1), directory: true);
            case "REPLACEFILE": ReplaceFile(Text(0), Text(1)); return null;
            case "DELETEFILE": DeleteFile(Text(0)); return null;
            case "DELETEDIRECTORY": DeleteDirectory(Text(0), Option(1)); return null;
            case "CREATETEMPFILE": return CreateTemporary(args.Count > 0 ? Text(0) : Path.GetTempPath(), directory: false);
            case "CREATETEMPDIRECTORY": return CreateTemporary(args.Count > 0 ? Text(0) : Path.GetTempPath(), directory: true);
            case "DATECREATED": return new DateTimeOffset(File.GetCreationTimeUtc(ExistingPath(Text(0))));
            case "DATEMODIFIED": return new DateTimeOffset(File.GetLastWriteTimeUtc(ExistingPath(Text(0))));
            case "READABLE" when args.Count == 1: return FileAccessRights.IsAllowed(Text(0), write: false);
            case "WRITABLE" when args.Count == 1: return FileAccessRights.IsAllowed(Text(0), write: true);
            case "READABLE": FileAccessRights.Allow(ExistingPath(Text(0)), write: false, Option(1)); return null;
            case "WRITABLE": FileAccessRights.Allow(ExistingPath(Text(0)), write: true, Option(1)); return null;
            case "JOINPATH": return Path.Join(Text(0), Text(1));
            case "FILENAME": return Path.GetFileName(Path.TrimEndingDirectorySeparator(Text(0)));
            case "FILEEXTENSION": return Path.GetExtension(Path.TrimEndingDirectorySeparator(Text(0)));
            case "PARENTDIRECTORY": return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Text(0))) ?? "";
            case "CURRENTDIRECTORY": return Environment.CurrentDirectory;
            case "HOMEDIRECTORY": return UserDirectory(Environment.SpecialFolder.UserProfile);
            case "DOCUMENTSDIRECTORY": return UserDirectory(Environment.SpecialFolder.MyDocuments);
            case "APPDATADIRECTORY": return UserDirectory(Environment.SpecialFolder.LocalApplicationData);
            case "TEMPDIRECTORY": return Path.TrimEndingDirectorySeparator(Path.GetTempPath());
            default: throw new InvalidOperationException($"Unknown file system routine '{name}'.");
        }
    }

    private static BasicArray List(string directory, string pattern, bool subdirectories, bool directories, SourceSpan span)
    {
        if (pattern.Length == 0 || pattern.AsSpan().ContainsAny('/', '\\'))
            throw new ArgumentException("The pattern matches names, so it cannot be empty or contain / or \\.");
        var paths = new FileSystemEnumerable<string>(Path.GetFullPath(directory), (ref FileSystemEntry entry) => entry.ToFullPath(),
            new EnumerationOptions { RecurseSubdirectories = subdirectories, AttributesToSkip = 0, IgnoreInaccessible = false })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory == directories &&
                FileSystemName.MatchesSimpleExpression(pattern, entry.FileName, ignoreCase: true),
            // A link can lead back to a directory that contains it.
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !IsLink(entry.ToFullPath(), entry.Attributes)
        };
        return BasicArray.FromValues("String", paths.Take(BasicArray.MaxLength + 1).Order(StringComparer.Ordinal).ToArray(), span);
    }

    private static void CopyFile(string sourcePath, string destinationPath, bool replace)
    {
        string source = ExistingFile(sourcePath), destination = FileDestination(destinationPath, replace);
        if (SamePath(source, destination))
            throw new IOException($"'{source}' cannot be copied to itself.");
        File.Copy(source, destination, replace);
    }

    private static void MoveFile(string sourcePath, string destinationPath, bool replace)
    {
        string source = ExistingFile(sourcePath), destination = FileDestination(destinationPath, replace);
        File.Move(source, destination, replace);
    }

    private static void ReplaceFile(string sourcePath, string destinationPath)
    {
        string source = ExistingFile(sourcePath), destination = FileDestination(destinationPath, replace: true);
        // Only a rename within one directory is certain to happen in a single step.
        if (!SamePath(Path.GetDirectoryName(source)!, Path.GetDirectoryName(destination)!) || SamePath(source, destination))
            throw new IOException($"The new contents must be in another file in the same directory as '{destination}'.");
        using (var contents = File.OpenHandle(source, FileMode.Open, FileAccess.Write))
            RandomAccess.FlushToDisk(contents);
        if (!File.Exists(destination))
        {
            File.Move(source, destination);
            return;
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(source, File.GetUnixFileMode(destination));
        File.Replace(source, destination, destinationBackupFileName: null, ignoreMetadataErrors: true);
    }

    private static void CopyDirectory(string sourcePath, string destinationPath)
    {
        string source = ExistingDirectory(sourcePath), destination = NewDirectory(source, destinationPath);
        Copy(new DirectoryInfo(source), destination);

        static void Copy(DirectoryInfo source, string destination)
        {
            // Keep a private directory private from the start, and writable until its contents are in place.
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(destination);
            else
                Directory.CreateDirectory(destination, source.UnixFileMode | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var entry in source.EnumerateFileSystemInfos("*", AllEntries))
            {
                var target = Path.Join(destination, entry.Name);
                if (entry.LinkTarget is { } link)
                {
                    if (entry is DirectoryInfo)
                        Directory.CreateSymbolicLink(target, link);
                    else
                        File.CreateSymbolicLink(target, link);
                }
                else if (entry is DirectoryInfo child)
                    Copy(child, target);
                else
                    File.Copy(entry.FullName, target);
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(destination, source.UnixFileMode);
        }
    }

    private static void MoveDirectory(string source, string destinationPath) =>
        Directory.Move(source, NewDirectory(source, destinationPath));

    private static string Rename(string source, string name, bool directory)
    {
        if (name is "" or "." or ".." || name.AsSpan().ContainsAny('/', '\\') || Path.GetFileName(name) != name)
            throw new ArgumentException($"'{name}' is not a plain name. Use Move{(directory ? "Directory" : "File")} to change directory.");
        string destination = ChangeablePath(Path.Join(Path.GetDirectoryName(source), name));
        // The same name in different letter case can already exist as the file being renamed.
        if (Path.Exists(destination) && (source == destination || !SamePath(source, destination)))
            throw new IOException($"'{destination}' already exists.");
        if (directory)
            Directory.Move(source, destination);
        else
            File.Move(source, destination);
        return destination;
    }

    private static void DeleteFile(string path)
    {
        string file = ExistingFile(path);
        // Deleting a link leaves the file it points to unchanged.
        if (!IsLink(file, File.GetAttributes(file)))
            RequireWritable(file);
        File.Delete(file);
    }

    private static void DeleteDirectory(string path, bool withContents)
    {
        string directory = ExistingDirectory(path);
        if (directory == Path.GetPathRoot(directory))
            throw new IOException($"'{directory}' is a root directory, which cannot be deleted.");
        if (IsWithin(Environment.CurrentDirectory, directory))
            throw new IOException($"'{directory}' is or contains the current directory, so it cannot be deleted.");
        if (IsLink(directory, File.GetAttributes(directory)))
        {
            RemoveDirectory(new DirectoryInfo(directory));
            return;
        }

        // Check everything first, so a protected file stops the deletion before anything has gone.
        RequireWritable(directory);
        var contents = new FileSystemEnumerable<string>(directory, (ref FileSystemEntry entry) => entry.ToFullPath(),
            new EnumerationOptions { RecurseSubdirectories = withContents, AttributesToSkip = 0, IgnoreInaccessible = false })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !IsLink(entry.ToFullPath(), entry.Attributes) || !withContents,
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !IsLink(entry.ToFullPath(), entry.Attributes)
        };
        foreach (var entry in contents)
        {
            if (!withContents)
                throw new IOException($"'{directory}' is not empty. Pass True as the second argument to delete its contents too.");
            RequireWritable(entry);
        }
        RemoveTree(new DirectoryInfo(directory));
    }

    // The library's own recursive deletion fails on Windows when a directory inside is a junction or is marked read-only.
    private static void RemoveTree(DirectoryInfo directory)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos("*", AllEntries).ToArray())
        {
            if (entry is not DirectoryInfo child)
                entry.Delete();
            else if (IsLink(child.FullName, child.Attributes))
                RemoveDirectory(child);
            else
                RemoveTree(child);
        }
        RemoveDirectory(directory);
    }

    private static void RemoveDirectory(DirectoryInfo directory)
    {
        // Windows Explorer marks directories with their own icon as read-only. It does not protect them, but prevents removal.
        if (OperatingSystem.IsWindows() && directory.Attributes.HasFlag(FileAttributes.ReadOnly))
            directory.Attributes &= ~FileAttributes.ReadOnly;
        directory.Delete();
    }

    private static string CreateTemporary(string parentPath, bool directory)
    {
        string parent = ExistingDirectory(parentPath);
        string path = Path.Join(parent, "geobasic-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)) + (directory ? "" : ".tmp"));
        // Only the user running the program can open temporary files. On Windows the parent directory decides.
        if (directory && OperatingSystem.IsWindows())
            Directory.CreateDirectory(path);
        else if (directory)
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new FileStream(path, options);
        }
        return path;
    }

    private static string UserDirectory(Environment.SpecialFolder folder)
    {
        string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        return path.Length > 0 ? path : throw new IOException("This user account has no such directory.");
    }

    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    // Cloud storage on Windows marks ordinary files in the same way as links, but they have no target.
    internal static bool IsLink(string path, FileAttributes attributes) =>
        attributes.HasFlag(FileAttributes.ReparsePoint) && new FileInfo(path).LinkTarget is not null;

    private static string ExistingPath(string path)
    {
        string full = ChangeablePath(path);
        return Path.Exists(full) ? full : throw new FileNotFoundException($"Could not find '{full}'.");
    }

    private static string ExistingFile(string path)
    {
        string full = ChangeablePath(path);
        if (Directory.Exists(full))
            throw new IOException($"'{full}' is a directory.");
        return File.Exists(full) ? full : throw new FileNotFoundException($"Could not find file '{full}'.");
    }

    private static string ExistingDirectory(string path)
    {
        string full = ChangeablePath(path);
        if (File.Exists(full))
            throw new IOException($"'{full}' is a file.");
        return Directory.Exists(full) ? full : throw new DirectoryNotFoundException($"Could not find directory '{full}'.");
    }

    private static string FileDestination(string path, bool replace)
    {
        string full = ChangeablePath(path);
        if (Directory.Exists(full))
            throw new IOException($"'{full}' is a directory. Include the file's name in the destination.");
        if (!File.Exists(full))
            return full;
        if (!replace)
            throw new IOException($"'{full}' already exists.");
        RequireWritable(full);
        return full;
    }

    private static string NewDirectory(string source, string path)
    {
        string full = ChangeablePath(path);
        if (Path.Exists(full))
            throw new IOException($"'{full}' already exists.");
        if (IsWithin(full, source))
            throw new IOException($"'{source}' cannot be placed inside itself.");
        return full;
    }

    private static void RequireWritable(string path)
    {
        if (!FileAccessRights.IsAllowed(path, write: true))
            throw new UnauthorizedAccessException($"'{path}' is protected. Use Writable(True) to allow changes to it.");
    }

    /// <summary>Resolves a path that is about to be used, refusing one which would reach a different name.</summary>
    private static string ChangeablePath(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        // Windows drops dots and spaces from the end of a name, so "notes.txt." would change "notes.txt".
        if (OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\", StringComparison.Ordinal) &&
            path.Split('/', '\\').Any(name => name is not ("" or "." or "..") && name[^1] is '.' or ' '))
            throw new IOException($"'{path}' has a name ending in a dot or space, which Windows does not keep.");
        return full;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool SamePath(string first, string second) => first.Equals(second, PathComparison);

    private static bool IsWithin(string path, string directory) => SamePath(path, directory) ||
        path.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar, PathComparison);
}
