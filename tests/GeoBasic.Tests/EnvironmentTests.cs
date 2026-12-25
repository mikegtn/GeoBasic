using System.Text;
using GeoBasic.Core;

/// <summary>Reading environment variables with the Environment routine, in source and compiled programs.</summary>
internal static class EnvironmentTests
{
    public static void Run()
    {
        ReadingVariables();
        SecretsStayOutOfCompiledPrograms();
        NamesFollowTheOperatingSystem();
        DeclaredRoutineTakesPriority();
        Failures();
    }

    public static void ReadingVariables() => WithVariables(names =>
    {
        Environment.SetEnvironmentVariable(names.Set, "clé=42;x");
        Environment.SetEnvironmentVariable(names.Empty, "");
        RunBoth($"""
            Dim key = Environment("{names.Set}")
            Print key = Nothing
            Print ToStr(key)
            Dim missing As String? = Environment("{names.Missing}")
            Print missing = Nothing
            Dim port As String = Environment("{names.Missing}", "8080")
            Print port
            Print Environment("{names.Set}", "unused")
            Print Environment("{names.Empty}") = Nothing
            Print Len(Environment("{names.Empty}", "unused"))
            Print "{names.Missing}".Environment("receiver")
            Transaction
                Print Environment("{names.Set}", "")
            End Transaction
            Function Repeated(count As Integer) As Integer
                Dim total = 0
                For i As Integer = 1 To count
                    total = total + Len(Environment("{names.Set}", ""))
                Next i
                Return total
            End Function
            Print Repeated(500)
            """, "False\nclé=42;x\nTrue\n8080\nclé=42;x\nFalse\n0\nreceiver\nclé=42;x\n4000");
    });

    public static void SecretsStayOutOfCompiledPrograms() => WithVariables(names => WithDirectory(directory =>
    {
        const string first = "secret-present-while-compiling";
        var source = Path.Combine(directory, "secret.bas");
        var compiled = Path.Combine(directory, "secret.blc");
        File.WriteAllText(source, $"Print Environment(\"{names.Set}\", \"\")");
        Environment.SetEnvironmentVariable(names.Set, first);
        BasicEngine.CompileFile(source, compiled);
        var bytes = File.ReadAllBytes(compiled);
        if (bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(first)) >= 0 ||
            bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(first)) >= 0)
            throw new InvalidOperationException("The compiled program contains the environment variable's value.");

        Environment.SetEnvironmentVariable(names.Set, "read-when-run");
        using var output = new StringWriter();
        BasicEngine.RunFile(compiled, output);
        ExpectOutput(output, "read-when-run");
    }));

    public static void NamesFollowTheOperatingSystem() => WithVariables(names =>
    {
        Environment.SetEnvironmentVariable(names.Set, "found");
        RunBoth($"Print Environment(\"{names.Set.ToLowerInvariant()}\", \"absent\")",
            OperatingSystem.IsWindows() ? "found" : "absent");
    });

    public static void DeclaredRoutineTakesPriority() => RunBoth("""
        Function Environment(name As String) As Integer
            Return Len(name)
        End Function
        Dim environment = 3
        Print Environment("PATH") + environment
        """, "7");

    public static void Failures()
    {
        foreach (var name in new[] { "\"\"", "\"A=B\"", "\"A\" & CharFromCode(0) & \"B\"" })
        {
            ExpectError($"Print Environment({name}) = Nothing", "variable name", runtime: true);
            ExpectError($"Print Environment({name}, \"default\")", "variable name", runtime: true);
        }
        ExpectError("Print Environment()", "expects 1 or 2 arguments", runtime: false);
        ExpectError("Print Environment(\"A\", \"B\", \"C\")", "expects 1 or 2 arguments", runtime: false);
        ExpectError("Print Environment(1)", "expects String for argument 1", runtime: false);
        ExpectError("Print Environment(\"A\", 8080)", "expects String for argument 2", runtime: false);
        ExpectError("Print Environment(\"A\", Nothing)", "expects String for argument 2", runtime: false);
        // A missing secret cannot reach a String unnoticed.
        ExpectError("Dim key As String = Environment(\"A\")", "String?", runtime: false);
    }

    private static void ExpectError(string source, string message, bool runtime)
    {
        try
        {
            if (runtime)
            {
                BasicEngine.Check(source);
                BasicEngine.Run(source, TextWriter.Null);
            }
            else BasicEngine.Check(source);
        }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected an error containing '{message}' for {source}.");
    }

    private static void RunBoth(string source, string expected) => WithDirectory(directory =>
    {
        var input = Path.Combine(directory, "check.bas");
        var compiled = Path.Combine(directory, "check.blc");
        File.WriteAllText(input, source);
        BasicEngine.CompileFile(input, compiled);
        foreach (var file in new[] { input, compiled })
        {
            using var output = new StringWriter();
            BasicEngine.RunFile(file, output);
            ExpectOutput(output, expected);
        }
    });

    private static void ExpectOutput(StringWriter output, string expected)
    {
        var actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        if (actual != expected)
            throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
    }

    private static void WithDirectory(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-environment-");
        try { action(directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }

    private static void WithVariables(Action<(string Set, string Empty, string Missing)> action)
    {
        string prefix = "GEOBASIC_TEST_" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        var names = (Set: prefix + "_SET", Empty: prefix + "_EMPTY", Missing: prefix + "_MISSING");
        try { action(names); }
        finally
        {
            Environment.SetEnvironmentVariable(names.Set, null);
            Environment.SetEnvironmentVariable(names.Empty, null);
        }
    }
}
