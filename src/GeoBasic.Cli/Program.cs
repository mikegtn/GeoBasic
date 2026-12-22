using GeoBasic.Core;
using GeoBasic.Cli;
using System.Text;

if (args.Length == 1 && args[0] == "debug-adapter")
    return DebugAdapter.Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h"))
{
    Console.WriteLine("""
        GeoBasic 0.38.0

        Usage:
          geobasic run <file.bas|file.blc>    Check and execute a BASIC program
          geobasic check <file.bas|file.blc>  Check syntax and types without running it
          geobasic compile <file.bas> [file.blc]  Compile a program or module to bytecode
          geobasic disassemble <file.blc>     Display compiled instructions
          geobasic symbols <file.blc>         Display compiled module declarations as JSON
          geobasic run -                     Read a program from standard input
          geobasic repl                      Start an interactive BASIC session
          geobasic debug-adapter             Run a Debug Adapter Protocol session over standard I/O
        """);
    return 0;
}

if (args.Length == 1 && args[0] == "repl")
    return Repl.Run(Console.In, Console.Out, Console.Error, !Console.IsInputRedirected);

bool fileCommand = args.Length == 2 && (args[0] is "run" or "check" or "disassemble" or "symbols");
bool compileCommand = args.Length is 2 or 3 && args[0] == "compile";
if (!fileCommand && !compileCommand)
{
    Console.Error.WriteLine("Usage: geobasic (run|check) <file.bas|file.blc>, geobasic compile <file.bas> [file.blc], geobasic disassemble <file.blc>, geobasic symbols <file.blc>, geobasic repl, or geobasic debug-adapter");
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
    else if (args[0] == "symbols")
    {
        BasicEngine.WriteSymbols(args[1], Console.Out);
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
