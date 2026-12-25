using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GeoBasic.Core;

namespace GeoBasic.Cli;

/// <summary>Hosts the independently compiled GeoBasic compiler in the release CLI.</summary>
internal static partial class SelfHostedCompiler
{
#if GEOBASIC_SELF_HOSTED
    internal static bool IsEnabled => true;
#else
    internal static bool IsEnabled => false;
#endif

    private const string ResourceName = "GeoBasic.Compiler.blc";

    internal static string Identity => IsEnabled ? "GeoBasic (self-hosted)" : "C# (reference)";

    /// <summary>Compiles with the compiler that this command uses for source files.</summary>
    internal static void Compile(string source, string output)
    {
        if (IsEnabled)
            CompileFile(source, output);
        else
            BasicEngine.CompileFile(source, output);
    }

    internal static void CompileFile(string source, string output)
    {
        var sourcePath = Path.GetFullPath(source);
        var outputPath = Path.GetFullPath(output);
        if (!Path.GetExtension(sourcePath).Equals(".bas", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Compilation requires a .bas source file.");
        if (!Path.GetExtension(outputPath).Equals(".blc", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Compiled output must have a .blc extension.");
        if (sourcePath.Equals(outputPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Compiled output cannot overwrite the source file.");

        Execute("compile", sourcePath, outputPath);
    }

    internal static void CheckFile(string source) => Execute("check", Path.GetFullPath(source), null);

    private static void Execute(string command, string sourcePath, string? outputPath)
    {
        // Report missing or inaccessible entry files through the ordinary CLI I/O
        // error path. Imports and compiler diagnostics are handled by the compiler.
        using (File.OpenRead(sourcePath)) { }

        using var stream = typeof(SelfHostedCompiler).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new IOException("The embedded GeoBasic compiler artifact is missing.");
        if (stream.Length <= 0 || stream.Length > BasicEngine.MaxCompiledProgramLength)
            throw new IOException("The embedded GeoBasic compiler artifact has an unsupported size.");
        var bytecode = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytecode);

        // A single JSON line preserves spaces, Unicode and line terminators in
        // paths, without exposing the interactive compiler's prompts or trimming.
        string request = JsonSerializer.Serialize(new { command, source = sourcePath, output = outputPath });
        using var input = new StringReader(request);
        try
        {
            BasicEngine.RunCompiledProgram(bytecode, ResourceName, TextWriter.Null, input);
        }
        catch (BasicException error) when (TryCompilerDiagnostic(error, sourcePath, out var diagnostic))
        {
            throw diagnostic;
        }
        catch (BasicException error) when (error.Message.StartsWith("Unable to save BinaryData:", StringComparison.Ordinal))
        {
            throw new IOException(error.Message, error);
        }
    }

    [GeneratedRegex(@":([1-9][0-9]*):([1-9][0-9]*): ", RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticLocation();

    private static bool TryCompilerDiagnostic(BasicException error, string entryPath, out BasicException diagnostic)
    {
        diagnostic = error;
        string? compilerPath = error.Span.SourceName?.Replace('\\', '/');
        if (compilerPath is null || !compilerPath.EndsWith("/CompilerSyntax.bas", StringComparison.OrdinalIgnoreCase))
            return false;

        // CompilerSyntax.Fail prefixes its message with the actual source location.
        // A path may contain colons, so prefer the exact entry path or a readable
        // imported path instead of splitting on the first colon.
        Match? chosen = null;
        foreach (Match location in DiagnosticLocation().Matches(error.Message))
        {
            if (location.Index == 0)
                continue;
            string source = error.Message[..location.Index];
            if (source.Equals(entryPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                chosen = location;
                break;
            }
            if (chosen is null || File.Exists(source))
                chosen = location;
        }

        if (chosen is null ||
            !int.TryParse(chosen.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int line) ||
            !int.TryParse(chosen.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int column))
            return false;

        var span = new SourceSpan(line, column) { SourceName = error.Message[..chosen.Index] };
        diagnostic = new BasicException(span, error.Message[(chosen.Index + chosen.Length)..]);
        return true;
    }
}
