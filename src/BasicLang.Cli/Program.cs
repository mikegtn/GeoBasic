using BasicLang.Core;
using BasicLang.Cli;
using System.Text;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h"))
{
    Console.WriteLine("""
        BasicLang 0.6.0

        Usage:
          basic run <file.bas>    Check and execute a BASIC program
          basic check <file.bas>  Check syntax and types without running it
          basic run -             Read a program from standard input
          basic repl              Start an interactive BASIC session
        """);
    return 0;
}

if (args.Length == 1 && args[0] == "repl")
    return Repl.Run(Console.In, Console.Out, Console.Error, !Console.IsInputRedirected);

if (args.Length != 2 || args[0] is not ("run" or "check"))
{
    Console.Error.WriteLine("Usage: basic (run|check) <file.bas> or basic repl");
    return 2;
}

var filename = args[1] == "-" ? "<stdin>" : args[1];
try
{
    if (args[0] == "check")
    {
        if (args[1] == "-")
            BasicEngine.Check(Console.In.ReadToEnd());
        else
            BasicEngine.CheckFile(args[1]);
        Console.WriteLine("OK");
    }
    else
    {
        if (args[1] == "-")
            BasicEngine.Run(Console.In.ReadToEnd(), Console.Out, Console.In);
        else
            BasicEngine.RunFile(args[1], Console.Out, Console.In);
    }
    return 0;
}
catch (BasicException ex)
{
    Console.Error.WriteLine($"{ex.Span.SourceName ?? filename}:{ex.Span.Line}:{ex.Span.Column}: error: {ex.Message}");
    return 1;
}
catch (IOException ex)
{
    Console.Error.WriteLine($"{filename}: error: {ex.Message}");
    return 2;
}
catch (UnauthorizedAccessException ex)
{
    Console.Error.WriteLine($"{filename}: error: {ex.Message}");
    return 2;
}
catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine($"{filename}: error: {ex.Message}");
    return 2;
}
