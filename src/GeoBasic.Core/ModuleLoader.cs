namespace GeoBasic.Core;

internal sealed class ModuleLoader(ModuleStoreChange? storeChange = null)
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly Dictionary<string, SourceUnit> byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SourceUnit> byPath = new(PathComparer);

    public IReadOnlySet<string> ModuleNames => byName.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string> BundledModules => byName.Where(pair => pair.Value.IsBundled)
        .Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<SourceUnit> CompiledModules => byName.Values.Where(unit => unit.CompiledCode is not null).ToArray();

    public ModuleLoader Clone()
    {
        var clone = new ModuleLoader(storeChange);
        foreach (var pair in byName)
            clone.byName.Add(pair.Key, pair.Value);
        foreach (var pair in byPath)
            clone.byPath.Add(pair.Key, pair.Value);
        return clone;
    }

    public ModuleLoadResult Load(ProgramSyntax program, string? filePath, IReadOnlySet<string> previousImports,
        BytecodeProgram? compiledCode = null)
    {
        var path = filePath is null ? null : FullPath(filePath, null, program.Span);
        var rootImports = new HashSet<string>(previousImports, StringComparer.OrdinalIgnoreCase);
        var newModules = new List<SourceUnit>();
        if (program.ModuleName is not null && path is not null && byPath.TryGetValue(path, out var existing))
        {
            rootImports.Add(existing.Syntax.ModuleName!);
            return ModuleEntry(program, path, rootImports, newModules);
        }

        var stack = new Stack<PendingUnit>();
        var activeNames = new Dictionary<string, PendingUnit>(StringComparer.OrdinalIgnoreCase);
        var activePaths = new HashSet<string>(PathComparer);

        Push(program, path, program.Span, compiledCode);

        // An explicit stack keeps dependency traversal independent of CLR stack depth.
        while (stack.Count > 0)
        {
            var frame = stack.Peek();
            if (frame.NextImport == frame.Syntax.Imports.Count)
            {
                stack.Pop();
                var unit = new SourceUnit(frame.Syntax, frame.FilePath, frame.Imports)
                {
                    CompiledCode = frame.CompiledCode
                };
                if (frame.Syntax.ModuleName is { } moduleName)
                {
                    byName.Add(moduleName, unit);
                    activeNames.Remove(moduleName);
                    if (frame.FilePath is not null)
                    {
                        byPath.Add(frame.FilePath, unit);
                        activePaths.Remove(frame.FilePath);
                    }
                    newModules.Add(unit);
                    if (stack.TryPeek(out var importer))
                        importer.Imports.Add(moduleName);
                    else
                    {
                        rootImports.Add(moduleName);
                        return ModuleEntry(program, path, rootImports, newModules);
                    }
                }
                else
                {
                    rootImports.UnionWith(unit.Imports);
                    return new ModuleLoadResult(unit with { Imports = rootImports }, newModules) { BundledModules = BundledModules };
                }
                continue;
            }

            var import = frame.Syntax.Imports[frame.NextImport++];

            // Inline declarations have no file to locate. A subsequent interactive
            // named import can still refer to such a module in the same session.
            if (!import.IsPath && byName.TryGetValue(import.Target, out var inline) && inline.FilePath is null)
            {
                if (inline.IsBundled)
                    OptionalLibraryModules.RequireProgram(import.Target, frame.Syntax.ModuleName, import.Span);
                frame.Imports.Add(inline.Syntax.ModuleName!);
                continue;
            }
            if (!import.IsPath && activeNames.TryGetValue(import.Target, out var activeInline) &&
                activeInline.FilePath is null)
                throw Cycle(import, stack, import.Target);

            string? importPath = ResolveImportPath(import, frame.FilePath, frame.Syntax.ModuleName is null);
            if (importPath is null)
            {
                OptionalLibraryModules.RequireProgram(import.Target, frame.Syntax.ModuleName, import.Span);
                if (byName.ContainsKey(import.Target) || activeNames.ContainsKey(import.Target))
                    throw new BasicException(import.Span, $"Module '{import.Target}' is already defined in this program.");
                var bundled = new SourceUnit(new ProgramSyntax([], [], [], import.Span) { ModuleName = import.Target },
                    null, new HashSet<string>(StringComparer.OrdinalIgnoreCase)) { IsBundled = true };
                byName.Add(import.Target, bundled);
                frame.Imports.Add(import.Target);
                continue;
            }
            if (activePaths.Contains(importPath))
                throw Cycle(import, stack, importPath);

            if (byPath.TryGetValue(importPath, out var cached))
            {
                ValidateImport(import, cached.Syntax, importPath);
                frame.Imports.Add(cached.Syntax.ModuleName!);
                continue;
            }

            var (importedSyntax, importedCode) = ReadImportedModule(import, importPath);
            ValidateImport(import, importedSyntax, importPath);
            Push(importedSyntax, importPath, import.Span, importedCode);
        }

        throw new InvalidOperationException("Dependency traversal did not produce an entry unit.");

        void Push(ProgramSyntax syntax, string? sourcePath, SourceSpan origin, BytecodeProgram? code)
        {
            var frame = new PendingUnit(syntax, sourcePath, code);
            if (syntax.ModuleName is { } moduleName)
            {
                if (syntax.Statements.Count != 0)
                    throw new BasicException(syntax.Statements[0].Span,
                        $"Module '{moduleName}' cannot contain executable top-level statements.");
                if (byName.TryGetValue(moduleName, out var registered))
                    throw DuplicateModule(origin, moduleName, Describe(registered.FilePath), Describe(sourcePath));
                if (activeNames.TryGetValue(moduleName, out var active))
                    throw DuplicateModule(origin, moduleName, Describe(active.FilePath), Describe(sourcePath));
                activeNames.Add(moduleName, frame);
                if (sourcePath is not null)
                    activePaths.Add(sourcePath);
            }
            stack.Push(frame);
        }
    }

    private ModuleLoadResult ModuleEntry(ProgramSyntax program, string? path,
        IReadOnlySet<string> imports, IReadOnlyList<SourceUnit> modules)
    {
        // A named entry registers its declarations as a module, not as a second
        // set of declarations in the ordinary program's global scope.
        var entry = new ProgramSyntax([], [], [], program.Span);
        return new ModuleLoadResult(new SourceUnit(entry, path, imports), modules) { BundledModules = BundledModules };
    }

    private string? ResolveImportPath(ImportDecl import, string? importerPath, bool isEntry)
    {
        var directory = importerPath is null
            ? Directory.GetCurrentDirectory() : Path.GetDirectoryName(importerPath)!;
        if (import.IsPath)
            return FullPath(import.Target, directory, import.Span);

        // An entry program named Math.bas or Inference.bas may import its
        // namesake native module without importing its own source or bytecode.
        if (isEntry && importerPath is not null && OptionalLibraryModules.IsModule(import.Target) &&
            Path.GetFileNameWithoutExtension(importerPath).Equals(import.Target, StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            foreach (var extension in new[] { ".blc", ".bas" })
            {
                var filename = import.Target + extension;
                var matches = ModuleStore.FindMatches(directory, filename, storeChange);
                if (matches.Length > 1)
                    throw new BasicException(import.Span,
                        $"Cannot import module '{import.Target}': more than one file matches '{filename}' in '{directory}'.");
                if (matches.Length == 1)
                    return Path.GetFullPath(matches[0]);
            }

            if (ModuleStore.Resolve(import.Target, import.Span, storeChange) is { } installed)
                return installed;
            if (OptionalLibraryModules.IsModule(import.Target))
                return null;
            throw new BasicException(import.Span,
                $"Cannot import module '{import.Target}': no matching '{import.Target}.blc' or '{import.Target}.bas' in '{directory}' or in the central module store.");
        }
        catch (Exception exception) when (IsPathError(exception))
        {
            throw new BasicException(import.Span,
                $"Cannot locate import '{import.Target}': {exception.Message}");
        }
    }

    private static string FullPath(string path, string? directory, SourceSpan span)
    {
        try
        {
            return directory is null ? Path.GetFullPath(path) : Path.GetFullPath(path, directory);
        }
        catch (Exception exception) when (IsPathError(exception))
        {
            throw new BasicException(span, $"Invalid source or import path '{path}': {exception.Message}");
        }
    }

    private (ProgramSyntax Syntax, BytecodeProgram? Code) ReadImportedModule(ImportDecl import, string path)
    {
        if (Path.GetExtension(path).Equals(".blc", StringComparison.OrdinalIgnoreCase))
        {
            BytecodeArtifact artifact;
            try
            {
                if (storeChange is not null && storeChange.Matches(path))
                    artifact = BytecodeFile.Read(storeChange.StagingPath ?? throw new FileNotFoundException("The module would be removed.", path));
                else
                    artifact = BytecodeFile.Read(path);
            }
            catch (Exception exception) when (IsPathError(exception))
            {
                throw new BasicException(import.Span,
                    $"Cannot read import '{import.Target}' at '{path}': {exception.Message}");
            }

            if (artifact.Kind != BytecodeArtifactKind.Module)
                throw new BasicException(import.Span,
                    $"Imported compiled file '{path}' must be a module, not a program.");
            return (artifact.Syntax, artifact.Code);
        }

        string source;
        try
        {
            source = File.ReadAllText(path);
        }
        catch (Exception exception) when (IsPathError(exception))
        {
            throw new BasicException(import.Span, $"Cannot read import '{import.Target}' at '{path}': {exception.Message}");
        }

        try
        {
            return (Parser.Parse(source, path), null);
        }
        catch (BasicException exception) when (exception.IsIncomplete)
        {
            // The REPL must ask for more input only when the user's own input is
            // incomplete, never when a dependency is missing its end delimiter.
            throw new BasicException(exception.Span, exception.Message);
        }
    }

    private static void ValidateImport(ImportDecl import, ProgramSyntax syntax, string path)
    {
        if (syntax.ModuleName is null)
            throw new BasicException(import.Span, $"Imported file '{path}' must declare a named module.");
        if (!import.IsPath && !syntax.ModuleName.Equals(import.Target, StringComparison.OrdinalIgnoreCase))
            throw new BasicException(import.Span,
                $"Import '{import.Target}' requires a module of that name, but '{path}' declares '{syntax.ModuleName}'.");
    }

    private static BasicException Cycle(ImportDecl import, IEnumerable<PendingUnit> stack, string target)
    {
        var chain = stack.Reverse().Select(unit => unit.Syntax.ModuleName ?? Describe(unit.FilePath));
        return new BasicException(import.Span, $"Import cycle: {string.Join(" -> ", chain.Append(target))}.");
    }

    private static BasicException DuplicateModule(SourceSpan span, string name, string firstPath, string secondPath) =>
        new(span, $"Module name '{name}' is already declared in '{firstPath}' and cannot also be declared in '{secondPath}'.");

    private static string Describe(string? path) => path ?? "inline source";

    private static bool IsPathError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private sealed class PendingUnit(ProgramSyntax syntax, string? filePath, BytecodeProgram? compiledCode)
    {
        public ProgramSyntax Syntax { get; } = syntax;
        public string? FilePath { get; } = filePath;
        public BytecodeProgram? CompiledCode { get; } = compiledCode;
        public HashSet<string> Imports { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int NextImport { get; set; }
    }
}
