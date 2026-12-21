namespace BasicLang.Core;

public static class BasicEngine
{
    public static void Check(string source)
    {
        var program = LoadProgram(Parser.Parse(source), null);
        TypeChecker.Check(program);
    }

    public static void CheckFile(string path)
    {
        var program = LoadFile(path);
        TypeChecker.Check(program);
    }

    public static void Run(string source, TextWriter output) => Run(source, output, null);

    public static void Run(string source, TextWriter output, TextReader? input)
    {
        var program = LoadProgram(Parser.Parse(source), null);
        TypeChecker.Check(program);
        Interpreter.Execute(program, output, input);
    }

    public static void RunFile(string path, TextWriter output, TextReader? input = null)
    {
        var program = LoadFile(path);
        TypeChecker.Check(program);
        Interpreter.Execute(program, output, input);
    }

    private static ProgramSyntax LoadFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return LoadProgram(Parser.Parse(File.ReadAllText(fullPath), fullPath), fullPath);
    }

    private static ProgramSyntax LoadProgram(ProgramSyntax program, string? filePath)
    {
        var loader = new ModuleLoader();
        var result = loader.Load(program, filePath, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return ModuleLinker.Link(result, loader.ModuleNames, []);
    }
}
