namespace BasicLang.Core;

public static class BasicEngine
{
    public static void Check(string source)
    {
        var program = Parser.Parse(source);
        TypeChecker.Check(program);
    }

    public static void Run(string source, TextWriter output) => Run(source, output, null);

    public static void Run(string source, TextWriter output, TextReader? input)
    {
        var program = Parser.Parse(source);
        TypeChecker.Check(program);
        Interpreter.Execute(program, output, input);
    }
}
