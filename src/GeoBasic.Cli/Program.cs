using GeoBasic.Core;
using GeoBasic.Cli;
using System.Text;

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = Encoding.UTF8;

if (StandaloneLinker.TryRunEmbedded(args, Console.Out, Console.In, out int embeddedExitCode))
    return embeddedExitCode;

if (args is [HttpWorker.Command, var application, var hostId] &&
    Console.IsInputRedirected && Console.IsOutputRedirected && int.TryParse(hostId, out int parentId) && parentId > 0)
    return await HttpWorker.RunAsync(application, parentId);

if (args.Length == 1 && args[0] == "debug-adapter")
    return DebugAdapter.Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

string commandName = typeof(SelfHostedCompiler).Assembly.GetName().Name!;
if (args is ["--version"])
{
    Console.WriteLine($"GeoBasic {CommandVersion.Text}");
    return 0;
}

if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h"))
{
    Console.WriteLine($$"""
        GeoBasic {{CommandVersion.Text}}
        Compiler: {{SelfHostedCompiler.Identity}}

        Usage:
          {{commandName}} run <file.bas|file.blc> [arguments]
                                             Check and execute a BASIC program with the shared runtime
          {{commandName}} serve <file.bas|file.blc> [--port PORT]
                                             Serve an HTTP and MCP application on loopback
          {{commandName}} check <file.bas|file.blc>  Check source or verify compiled bytecode without running it
          {{commandName}} compile <file.bas> [file.blc]  Compile a program or module to bytecode
          {{commandName}} link <program.blc> [output] [--rid RID] [--template PATH]
                                             Create a standalone native executable
          {{commandName}} search-module <name>      Find modules in the online repository. The name can use * and ?
          {{commandName}} search-updates            List installed modules with a newer version in the repository
          {{commandName}} install-module <name>     Check, compile and install a module from the repository
          {{commandName}} update-module <name>      Update an installed module if the repository has a newer version
          {{commandName}} install-module <file.blc> Install a compiled module in the central store
          {{commandName}} update-module <file.blc>  Replace an installed compiled module
          {{commandName}} remove-module <name>      Remove an installed module by name
          {{commandName}} query-modules [--json]    List available modules and locations
          {{commandName}} save-credential <name>    Ask for a secret and save it for programs that import Credentials
          {{commandName}} disassemble <file.blc>     Display compiled instructions
          {{commandName}} symbols <file.blc>         Display compiled module declarations as JSON
          {{commandName}} run - [arguments]         Read a program from standard input
          {{commandName}} repl                      Start an interactive BASIC session
          {{commandName}} debug-adapter             Run a Debug Adapter Protocol session over standard I/O
          {{commandName}} --version                 Display the version
        """);
    return 0;
}

if (args.Length == 1 && args[0] == "repl")
    return Repl.Run(Console.In, Console.Out, Console.Error, !Console.IsInputRedirected);

// Everything after the file belongs to the program that runs, including words that look like options.
bool runCommand = args.Length >= 2 && args[0] == "run";
bool fileCommand = args.Length == 2 && (args[0] is "check" or "disassemble" or "symbols");
bool compileCommand = args.Length is 2 or 3 && args[0] == "compile";
bool linkCommand = args[0] == "link";
bool serveCommand = args[0] == "serve";
bool moduleCommand = ModuleCommands.IsCommand(args[0]);
bool credentialCommand = args[0] == "save-credential";
if (!runCommand && !fileCommand && !compileCommand && !linkCommand && !serveCommand && !moduleCommand && !credentialCommand)
{
    Console.Error.WriteLine($"Invalid GeoBasic command or arguments. Run {commandName} --help for usage.");
    return 2;
}

var filename = args.Length < 2 ? args[0] : args[1] == "-" ? "<stdin>" : args[1];
try
{
    if (serveCommand)
        return await ServeCommand.ExecuteAsync(args[1..], commandName);
    if (linkCommand)
        return StandaloneLinker.Link(args, Console.Out);
    if (moduleCommand)
        return ModuleCommands.Execute(args, Console.Out);
    if (credentialCommand)
        return CredentialCommand.Execute(args, Console.In, Console.Out);
    if (args[0] == "compile")
    {
        var outputPath = args.Length == 3 ? args[2] : Path.ChangeExtension(args[1], ".blc");
        SelfHostedCompiler.Compile(args[1], outputPath);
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
        else if (SelfHostedCompiler.IsEnabled && Path.GetExtension(args[1]).Equals(".bas", StringComparison.OrdinalIgnoreCase))
            SelfHostedCompiler.CheckFile(args[1]);
        else
            BasicEngine.CheckFile(args[1]);
        Console.WriteLine("OK");
    }
    else
    {
        var command = new BasicCommand(args[2..]);
        if (args[1] == "-")
            BasicEngine.Run(Console.In.ReadToEnd(), Console.Out, Console.In, command);
        else
            BasicEngine.RunFile(args[1], Console.Out, Console.In, command);
        return command.ExitCode;
    }
    return 0;
}
catch (BasicException ex)
{
    Console.Error.WriteLine($"{ex.Span.SourceName ?? filename}:{ex.Span.Line}:{ex.Span.Column}: error: {ex.Message}");
    return 1;
}
catch (Exception ex) when (ex is ModuleRepositoryException or CredentialStoreException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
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
