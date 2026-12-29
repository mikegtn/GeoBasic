namespace GeoBasic.Core;

/// <summary>Maintains BASIC declarations and runtime state across submissions.</summary>
public sealed class BasicSession(TextWriter output, TextReader? input = null) : IDisposable
{
    private readonly List<ClassDecl> classes = [];
    private readonly List<RoutineDecl> routines = [];
    private readonly List<RecordDecl> records = [];
    private readonly List<EnumDecl> enums = [];
    private readonly List<InterfaceDecl> interfaces = [];
    private readonly List<Stmt> completedStatements = [];
    private Dictionary<string, LiteralExpr> constants = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> usedBuiltins = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> concreteClasses = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> concreteRoutines = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> concreteInterfaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> loadedBytecode = new(StringComparer.OrdinalIgnoreCase);
    private ModuleLoader moduleLoader = new();
    private IReadOnlySet<string> visibleImports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private Interpreter.Execution execution = NewExecution(output, input);

    /// <summary>The exit code set by the session's statements, or 0.</summary>
    public int ExitCode => execution.ExitCode;

    public void Submit(string source, string? sourceName = null) =>
        SubmitProgram(Parser.Parse(source, sourceName), null);

    public void LoadFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        try
        {
            if (Path.GetExtension(fullPath).Equals(".blc", StringComparison.OrdinalIgnoreCase))
            {
                var artifact = BytecodeFile.Read(fullPath);
                if (artifact.Kind != BytecodeArtifactKind.Module || artifact.Syntax.ModuleName is null)
                    throw new BasicException(new SourceSpan(1, 1) { SourceName = fullPath },
                        "Only compiled modules can be loaded into an interactive session; run a compiled program using geobasic run.");
                SubmitProgram(artifact.Syntax, fullPath, artifact.Code);
                return;
            }

            SubmitProgram(Parser.Parse(File.ReadAllText(fullPath), fullPath), fullPath);
        }
        catch (BasicException ex) when (ex.IsIncomplete)
        {
            throw new BasicException(ex.Span, ex.Message);
        }
    }

    private void SubmitProgram(ProgramSyntax program, string? filePath, BytecodeProgram? compiledCode = null)
    {
        var candidateLoader = moduleLoader.Clone();
        var result = candidateLoader.Load(program, filePath, visibleImports, compiledCode);
        var candidateConstants = new Dictionary<string, LiteralExpr>(constants, StringComparer.OrdinalIgnoreCase);
        var submission = ModuleLinker.Link(result, candidateLoader.ModuleNames,
            completedStatements.OfType<DimStmt>().Select(declaration => declaration.Name),
            enums.Select(declaration => declaration.Name).Where(name => !name.Contains('.')), candidateConstants,
            new ProgramSyntax(classes, routines, [], program.Span) { Interfaces = interfaces });
        CheckPreviouslyDeclaredTypes(submission);
        foreach (var routine in submission.Routines)
        {
            if (usedBuiltins.Contains(routine.Name))
                throw new BasicException(routine.Span,
                    $"Cannot declare routine '{routine.Name}' because the session already uses that built-in routine.");
        }

        var combined = new ProgramSyntax(
            classes.Concat(submission.Classes).ToArray(),
            routines.Concat(submission.Routines).ToArray(),
            completedStatements.Concat(submission.Statements).ToArray(),
            submission.Span)
        {
            Records = records.Concat(submission.Records).ToArray(),
            Enums = enums.Concat(submission.Enums).ToArray(),
            Interfaces = interfaces.Concat(submission.Interfaces).ToArray()
        };

        // Retain the linked templates and instantiate the complete source before changing runtime state.
        // Existing concrete declarations and compiled bodies are kept across submissions.
        var expanded = GenericSpecializer.Expand(combined);
        var candidateBuiltins = TypeChecker.CheckAndCollectBuiltins(expanded);
        var candidateCode = BasicEngine.VerifyCompiledModules(expanded, candidateLoader.CompiledModules);
        var additions = submission with
        {
            Classes = expanded.Classes.Where(item => !concreteClasses.Contains(item.Name)).ToArray(),
            Routines = expanded.Routines.Where(item => !concreteRoutines.Contains(item.Name)).ToArray(),
            Records = expanded.Records.Skip(records.Count).ToArray(),
            Interfaces = expanded.Interfaces.Where(item => !concreteInterfaces.Contains(item.Name)).ToArray(),
            Statements = expanded.Statements.Skip(completedStatements.Count).ToArray()
        };
        execution.AddSpecializedMethods(expanded.Classes);
        execution.AddDeclarations(additions);
        concreteClasses.UnionWith(additions.Classes.Select(item => item.Name));
        concreteRoutines.UnionWith(additions.Routines.Select(item => item.Name));
        concreteInterfaces.UnionWith(additions.Interfaces.Select(item => item.Name));
        if (candidateCode is not null)
        {
            var newBodies = candidateCode.Bodies.Where(body => !loadedBytecode.Contains(body.Key)).ToArray();
            if (newBodies.Length > 0)
                execution.AddBytecode(new BytecodeProgram(newBodies));
            loadedBytecode.UnionWith(newBodies.Select(body => body.Key));
        }
        classes.AddRange(submission.Classes);
        routines.AddRange(submission.Routines);
        records.AddRange(submission.Records);
        enums.AddRange(submission.Enums);
        interfaces.AddRange(submission.Interfaces);
        usedBuiltins.UnionWith(candidateBuiltins);
        moduleLoader = candidateLoader;
        constants = candidateConstants;
        visibleImports = result.Entry.Imports;

        try
        {
            for (int i = 0; i < additions.Statements.Count; i++)
            {
                execution.ExecuteTopLevel(additions.Statements[i]);
                completedStatements.Add(submission.Statements[i]);
            }
            execution.CompleteAsync();
        }
        catch
        {
            execution.CancelAsync();
            throw;
        }
    }

    public void Reset()
    {
        execution.CancelAsync();
        execution.CloseNativeResources();
        classes.Clear();
        routines.Clear();
        records.Clear();
        enums.Clear();
        interfaces.Clear();
        completedStatements.Clear();
        constants.Clear();
        usedBuiltins.Clear();
        concreteClasses.Clear();
        concreteRoutines.Clear();
        concreteInterfaces.Clear();
        loadedBytecode.Clear();
        moduleLoader = new ModuleLoader();
        visibleImports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        execution = NewExecution(output, input);
    }

    public void Dispose()
    {
        execution.CancelAsync();
        execution.CloseNativeResources();
    }

    private void CheckPreviouslyDeclaredTypes(ProgramSyntax submission)
    {
        var existingNames = classes.Select(declaration => declaration.Name)
            .Concat(records.Select(declaration => declaration.Name))
            .Concat(enums.Select(declaration => declaration.Name))
            .Concat(interfaces.Select(declaration => declaration.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var newTypes = submission.Classes.Select(declaration => (declaration.Name, declaration.Span))
            .Concat(submission.Records.Select(declaration => (declaration.Name, declaration.Span)))
            .Concat(submission.Enums.Select(declaration => (declaration.Name, declaration.Span)))
            .Concat(submission.Interfaces.Select(declaration => (declaration.Name, declaration.Span)));

        foreach (var declaration in newTypes)
        {
            if (existingNames.Contains(declaration.Name))
                throw new BasicException(declaration.Span, $"Type '{declaration.Name}' is already declared in this session.");
        }
    }

    private static Interpreter.Execution NewExecution(TextWriter output, TextReader? input) =>
        new(new ProgramSyntax([], [], [], new SourceSpan(1, 1)), output, input ?? TextReader.Null);
}
