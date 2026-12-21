using BasicLang.Core;
using BasicLang.Cli;
using System.Text;

if (args.Length == 1 && args[0] == "debug-adapter")
    return DebugAdapter.Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h"))
{
    Console.WriteLine("""
        BasicLang 0.9.0

        Usage:
          basic run <file.bas|file.blc>    Check and execute a BASIC program
          basic check <file.bas|file.blc>  Check syntax and types without running it
          basic compile <file.bas> [file.blc]  Compile a program or module to bytecode
          basic disassemble <file.blc>     Display compiled instructions
          basic run -                     Read a program from standard input
          basic repl                      Start an interactive BASIC session
          basic debug-adapter             Run a Debug Adapter Protocol session over standard I/O
        """);
    return 0;
}

if (args.Length == 1 && args[0] == "repl")
    return Repl.Run(Console.In, Console.Out, Console.Error, !Console.IsInputRedirected);

bool fileCommand = args.Length == 2 && (args[0] is "run" or "check" or "disassemble");
bool compileCommand = args.Length is 2 or 3 && args[0] == "compile";
if (!fileCommand && !compileCommand)
{
    Console.Error.WriteLine("Usage: basic (run|check) <file.bas|file.blc>, basic compile <file.bas> [file.blc], basic disassemble <file.blc>, basic repl, or basic debug-adapter");
    return 2;
}

var filename = args[1] == "-" ? "<stdin>" : args[1];
try
{
    if (args[0] == "compile")
    {
        var outputPath = args.Length == 3 ? args[2] : Path.ChangeExtension(args[1], ".blc");
        BasicEngine.CompileFile(args[1], outputPath);
        Console.WriteLine($"Compiled {Path.GetFullPath(outputPath)}");
    }
    else if (args[0] == "disassemble")
    {
        BasicEngine.DisassembleFile(args[1], Console.Out);
    }
    else if (args[0] == "check")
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
