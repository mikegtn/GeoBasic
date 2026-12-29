namespace GeoBasic.Core;

public static class BasicEngine
{
    /// <summary>Maximum encoded size of a compiled program, including its checksum.</summary>
    public const int MaxCompiledProgramLength = BytecodeFile.MaxFileLength;

    public static void Check(string source) => LoadProgram(Parser.Parse(source), null);

    public static void CheckFile(string path) => LoadFile(path);

    public static void Run(string source, TextWriter output) => Run(source, output, null);

    /// <param name="command">Supplies the program's arguments and receives its exit code.</param>
    public static void Run(string source, TextWriter output, TextReader? input, BasicCommand? command = null)
    {
        Execute(LoadProgram(Parser.Parse(source), null), output, input, command);
    }

    /// <param name="command">Supplies the program's arguments and receives its exit code.</param>
    public static void RunFile(string path, TextWriter output, TextReader? input = null, BasicCommand? command = null)
    {
        Execute(LoadFile(path), output, input, command);
    }

    /// <summary>Validates a fully linked compiled program held in memory.</summary>
    public static void CheckCompiledProgram(byte[] bytecode, string sourceName) =>
        LoadCompiledProgram(BytecodeFile.Read(bytecode, sourceName), sourceName);

    /// <summary>Snapshot an application and its imports for distribution to isolated execution processes.
    /// The receiving process must verify the image before use.</summary>
    public static byte[] ReadProgramImage(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (Path.GetExtension(fullPath).Equals(".blc", StringComparison.OrdinalIgnoreCase))
            return BytecodeFile.ReadBytes(fullPath);
        if (!Path.GetExtension(fullPath).Equals(".bas", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Supply a .bas or .blc program.", nameof(path));
        var artifact = CompileSource(fullPath);
        if (artifact.Kind != BytecodeArtifactKind.Program)
            throw new BasicException(artifact.Syntax.Span, "A named module cannot run as an application.");
        return BytecodeFile.Encode(artifact);
    }

    /// <summary>Verify a linked program once for repeated execution with fresh state.</summary>
    public static PreparedProgram PrepareCompiledProgram(byte[] bytecode, string sourceName)
    {
        var program = LoadCompiledProgram(BytecodeFile.Read(bytecode, sourceName), sourceName);
        return new PreparedProgram(program.Syntax, program.Code!);
    }

    public sealed class PreparedProgram
    {
        private readonly ProgramSyntax syntax;
        private readonly BytecodeProgram code;

        internal PreparedProgram(ProgramSyntax syntax, BytecodeProgram code)
        {
            this.syntax = syntax;
            this.code = code;
        }

        /// <returns>False if a cancelled Wait sender is still running and the process should be retired.</returns>
        public bool Run(TextWriter output, TextReader input, BasicCommand command) =>
            !Interpreter.Execute(syntax, output, input, code, command).HasActiveWorkers;
    }

    /// <summary>Executes a fully linked compiled program directly from memory.</summary>
    public static void RunCompiledProgram(byte[] bytecode, string sourceName, TextWriter output, TextReader? input = null,
        BasicCommand? command = null) =>
        Execute(LoadCompiledProgram(BytecodeFile.Read(bytecode, sourceName), sourceName), output, input, command);

    public static BasicDebugProgram PrepareDebugFile(string path)
    {
        var program = LoadFile(path);
        return new BasicDebugProgram(program.Syntax, program.Code);
    }

    public static void CompileFile(string path, string outputPath)
    {
        var sourcePath = Path.GetFullPath(path);
        var compiledPath = Path.GetFullPath(outputPath);
        if (!Path.GetExtension(sourcePath).Equals(".bas", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Compilation requires a .bas source file.", nameof(path));
        if (!Path.GetExtension(compiledPath).Equals(".blc", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Compiled output must have a .blc extension.", nameof(outputPath));
        if (sourcePath.Equals(compiledPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Compiled output cannot overwrite the source file.", nameof(outputPath));

        BytecodeFile.Write(compiledPath, CompileSource(sourcePath));
    }

    private static BytecodeArtifact CompileSource(string sourcePath)
    {
        var source = Parser.Parse(File.ReadAllText(sourcePath), sourcePath);
        var loaded = LoadProgram(source, sourcePath);
        var generated = BytecodeCompiler.Compile(loaded.Syntax);
        var code = new BytecodeProgram(generated.Bodies.Select(body => loaded.Code?.Find(body.Key) ?? body));

        BytecodeArtifact artifact;
        if (source.ModuleName is { } moduleName)
        {
            // Specializations are derived from the retained templates whenever a module is linked,
            // since future callers can request type arguments not known at this compilation.
            var moduleCode = new BytecodeProgram(code.Bodies.Where(body =>
                BytecodeKeys.BelongsToModule(body.Key, moduleName) && !GenericSpecializer.IsSpecialization(body.Key)));
            artifact = new BytecodeArtifact(BytecodeArtifactKind.Module, source, moduleCode);
        }
        else
        {
            artifact = new BytecodeArtifact(BytecodeArtifactKind.Program, ApiType.ExcludeFromMetadata(loaded.Syntax), code);
        }

        return artifact;
    }

    /// <summary>Writes the editor declaration index of a validated compiled module as JSON.</summary>
    public static void WriteSymbols(string path, TextWriter output)
    {
        var fullPath = Path.GetFullPath(path);
        if (!Path.GetExtension(fullPath).Equals(".blc", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Symbol extraction requires a .blc compiled module.", nameof(path));

        var artifact = BytecodeFile.Read(fullPath);
        if (artifact.Kind != BytecodeArtifactKind.Module)
            throw new BasicException(new SourceSpan(1, 1) { SourceName = fullPath },
                "Symbol extraction requires a compiled module, not a program.");

        // Resolve dependencies and verify instructions and types without executing the module.
        var constants = new Dictionary<string, LiteralExpr>(StringComparer.OrdinalIgnoreCase);
        LoadProgram(artifact.Syntax, fullPath, artifact.Code, constants: constants);
        CompiledModuleSymbols.Write(artifact.Syntax, constants, fullPath, output);
    }

    public static void DisassembleFile(string path, TextWriter output)
    {
        var artifact = BytecodeFile.Read(Path.GetFullPath(path));
        output.WriteLine($"GeoBasic bytecode: {artifact.Kind.ToString().ToLowerInvariant()}");
        foreach (var body in artifact.Code.Bodies)
        {
            output.WriteLine();
            output.WriteLine($"{body.Key}:");
            for (var index = 0; index < body.Instructions.Count; index++)
            {
                var instruction = body.Instructions[index];
                var operands = FormatOperands(instruction);
                var location = instruction.Span;
                output.WriteLine($"  {index:D4} {instruction.Code}{operands}  ; {location.SourceName ?? "<source>"}:{location.Line}:{location.Column}");
            }
        }
    }

    private static string FormatOperands(Instruction instruction)
    {
        var values = new List<string>();
        if (instruction.Text is not null)
            values.Add(System.Text.Json.JsonSerializer.Serialize(instruction.Text));
        if (instruction.TypeName is not null)
            values.Add(instruction.TypeName);

        switch (instruction.Code)
        {
            case OpCode.PushInteger:
                values.Add(instruction.Integer.ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
            case OpCode.PushDouble:
                values.Add(instruction.Double.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                break;
            case OpCode.PushBoolean:
                values.Add(instruction.Flag.ToString());
                break;
            case OpCode.Jump or OpCode.JumpIfTrue or OpCode.JumpIfFalse or OpCode.ForTest or OpCode.ForNext:
            case OpCode.CallRoutine or OpCode.CallMethod or OpCode.NewObject or OpCode.PackArguments:
            case OpCode.AsyncStartRoutine or OpCode.AsyncStartMethod or OpCode.WaitStartRoutine or OpCode.WaitStartMethod:
            case OpCode.TryEnter or OpCode.CatchStart or OpCode.FinallyStart or OpCode.TransactionEnter or OpCode.LeaveLoop:
            case OpCode.ForEachTest or OpCode.ForEachNext:
            case OpCode.ReadMember:
                values.Add(instruction.Operand.ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
        }

        if (instruction.Flag && instruction.Code != OpCode.PushBoolean)
            values.Add("flag");
        return values.Count == 0 ? "" : " " + string.Join(" ", values);
    }

    private static void Execute(LoadedProgram program, TextWriter output, TextReader? input, BasicCommand? command = null) =>
        Interpreter.Execute(program.Syntax, output, input, program.Code, command);

    private static LoadedProgram LoadFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (Path.GetExtension(fullPath).Equals(".blc", StringComparison.OrdinalIgnoreCase))
        {
            var artifact = BytecodeFile.Read(fullPath);
            if (artifact.Kind == BytecodeArtifactKind.Module)
            {
                if (artifact.Syntax.ModuleName is null)
                    throw new BasicException(new SourceSpan(1, 1) { SourceName = fullPath },
                        "Compiled module metadata must declare a named module.");
                return LoadProgram(artifact.Syntax, fullPath, artifact.Code);
            }

            return LoadCompiledProgram(artifact, fullPath);
        }
        return LoadProgram(Parser.Parse(File.ReadAllText(fullPath), fullPath), fullPath);
    }

    private static LoadedProgram LoadCompiledProgram(BytecodeArtifact artifact, string sourceName)
    {
        if (artifact.Kind != BytecodeArtifactKind.Program)
            throw new BasicException(new SourceSpan(1, 1) { SourceName = sourceName },
                "A standalone executable requires a compiled program, not a module.");
        if (artifact.Syntax.ModuleName is not null || artifact.Syntax.Imports.Count != 0)
            throw new BasicException(new SourceSpan(1, 1) { SourceName = sourceName },
                "Compiled program metadata must be fully linked.");

        if (artifact.Syntax.Classes.Any(item => item.TypeParameters is not null ||
                item.Members.OfType<RoutineDecl>().Any(routine => routine.TypeParameters is not null)) ||
            artifact.Syntax.Interfaces.Any(item => item.TypeParameters is not null || item.Members.OfType<RoutineDecl>().Any(routine => routine.TypeParameters is not null)) ||
            artifact.Syntax.Routines.Any(item => item.TypeParameters is not null))
            throw new BasicException(artifact.Syntax.Span, "Compiled program metadata contains unresolved generic templates.");
        if (artifact.Syntax.Constants is not null)
            throw new BasicException(artifact.Syntax.Span, "Compiled program metadata contains unresolved constants.");
        var linked = ApiType.Include(artifact.Syntax);
        TypeChecker.Check(linked);
        return new LoadedProgram(linked, BytecodeCompiler.Verify(linked, artifact.Code));
    }

    internal static void ValidateModule(BytecodeArtifact artifact, string path, ModuleLoader loader)
    {
        if (artifact.Kind != BytecodeArtifactKind.Module || artifact.Syntax.ModuleName is null)
            throw new BasicException(new SourceSpan(1, 1) { SourceName = path },
                "Module installation requires a compiled named module.");
        LoadProgram(artifact.Syntax, path, artifact.Code, loader);
    }

    private static LoadedProgram LoadProgram(ProgramSyntax program, string? filePath, BytecodeProgram? code = null,
        ModuleLoader? loader = null, Dictionary<string, LiteralExpr>? constants = null)
    {
        loader ??= new ModuleLoader();
        var result = loader.Load(program, filePath, new HashSet<string>(StringComparer.OrdinalIgnoreCase), code);
        var linked = GenericSpecializer.Expand(ModuleLinker.Link(result, loader.ModuleNames, [], constants: constants));
        TypeChecker.Check(linked);
        return new LoadedProgram(linked, VerifyCompiledModules(linked, result.NewModules));
    }

    internal static BytecodeProgram? VerifyCompiledModules(ProgramSyntax linked, IReadOnlyList<SourceUnit> modules)
    {
        var compiledModules = modules.Where(module => module.CompiledCode is not null).ToArray();
        if (compiledModules.Length == 0)
            return null;

        var ordinary = linked with
        {
            Classes = linked.Classes.Where(item => !GenericSpecializer.IsSpecialization(item.Name))
                .Select(item => item with
                {
                    Members = item.Members.Where(member => !GenericSpecializer.IsSpecialization(member.Name)).ToArray()
                }).ToArray(),
            Routines = linked.Routines.Where(item => !GenericSpecializer.IsSpecialization(item.Name)).ToArray()
        };
        var bodies = new List<BytecodeBody>();
        var generated = BytecodeCompiler.Compile(linked).Bodies.Where(body => GenericSpecializer.IsSpecialization(body.Key)).ToArray();
        foreach (var module in compiledModules)
        {
            string name = module.Syntax.ModuleName!;
            bodies.AddRange(BytecodeCompiler.Verify(ordinary, module.CompiledCode!, name).Bodies);
            bodies.AddRange(generated.Where(body => BytecodeKeys.BelongsToModule(body.Key, name)));
        }
        return bodies.Count == 0 ? null : new BytecodeProgram(bodies);
    }

    private sealed record LoadedProgram(ProgramSyntax Syntax, BytecodeProgram? Code);
}
