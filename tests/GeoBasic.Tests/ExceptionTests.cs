using GeoBasic.Core;

internal static class ExceptionTests
{
    public static void ExecutionParity()
    {
        const string source = """
            Function Recover(value As Integer) As Integer
                Try
                    If value = 0 Then
                        Throw "no value"
                    End If
                    Return value
                Catch err As Exception
                    Print err.Message
                    Print err.Line
                    Return -1
                Finally
                    Print "recover cleanup"
                End Try
            End Function

            Print Recover(5)
            Print Recover(0)
            Dim empty As Exception
            Print empty = Nothing
            Dim created = New Exception("new error")
            Print created.Message
            Print created.Line
            Try
                Throw created
            Catch err
                Print err.Message
                Print err.Line > 0
            End Try
            Try
                Try
                    Throw "original"
                Catch inner
                    Print inner.Message
                    Throw
                Finally
                    Print "inner cleanup"
                End Try
            Catch outer
                Print outer.Message
            Finally
                Print "outer cleanup"
            End Try
            Try
                Try
                    Throw "discarded"
                Finally
                    Throw New Exception("replacement")
                End Try
            Catch changed
                Print changed.Message
            End Try
            Try
                For i As Integer = 0 To 2
                    Dim values = New Integer[1]
                    Print values[4]
                Next i
            Catch problem
                Print problem.Message
            Finally
                Print "loop cleanup"
            End Try
            Try
                Print 1 \ 0
            Catch problem
                Print problem.Message
            End Try
            For i As Integer = 1 To 2
                Try
                    Print i
                Finally
                    Print "iteration cleanup"
                End Try
            Next i
            Print "done"
            """;
        WithFiles((directory) =>
        {
            var path = Path.Combine(directory, "main.bas");
            var compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            string interpreted = Run(path);
            string bytecode = Run(compiled);
            Require(interpreted == bytecode, $"Source and bytecode exception traces differ.\n{interpreted}\n{bytecode}");
            string expected = "recover cleanup\n5\nno value\n4\nrecover cleanup\n-1\nTrue\nnew error\n0\n" +
                "new error\nTrue\noriginal\ninner cleanup\noriginal\nouter cleanup\nreplacement\n" +
                "Array index 4 is out of bounds for length 1.\nloop cleanup\nDivision by zero.\n" +
                "1\niteration cleanup\n2\niteration cleanup\ndone\n";
            Require(interpreted == expected, $"Unexpected exception execution trace:\n{interpreted}");

            File.WriteAllText(path, "Try\n    Throw \"unhandled\"\nFinally\n    Print \"cleaned\"\nEnd Try\n");
            BasicEngine.CompileFile(path, compiled);
            foreach (string entry in new[] { path, compiled })
            {
                using var output = new StringWriter();
                try
                {
                    BasicEngine.RunFile(entry, output);
                    throw new InvalidOperationException("Expected unhandled exception.");
                }
                catch (BasicException ex)
                {
                    Require(ex.Message == "unhandled" && ex.Span.Line == 2, "Incorrect unhandled exception origin.");
                    Require(Normalize(output.ToString()) == "cleaned\n", "Unhandled exception skipped Finally.");
                }
            }
        });
    }

    public static void ModulesAndInteractive()
    {
        WithFiles(directory =>
        {
            string module = Path.Combine(directory, "Helpers.bas");
            string entry = Path.Combine(directory, "main.bas");
            File.WriteAllText(module, """
                Module Helpers
                    Sub Fail()
                        Try
                            Throw "module error"
                        Finally
                            Print "module cleanup"
                        End Try
                    End Sub
                End Module
                """);
            File.WriteAllText(entry, """
                Import Helpers
                Try
                    Helpers.Fail()
                Catch err
                    Print err.Message
                    Print err.Line
                    Print err.Source = ""
                Finally
                    Print "entry cleanup"
                End Try
                """);
            string expected = "module cleanup\nmodule error\n4\nFalse\nentry cleanup\n";
            Require(Run(entry) == expected, "Source module exception did not propagate to caller.");
            BasicEngine.CompileFile(module, Path.ChangeExtension(module, ".blc"));
            File.Delete(module);
            Require(Run(entry) == expected, "Compiled module exception did not propagate to caller.");
            BasicEngine.CompileFile(entry, Path.ChangeExtension(entry, ".blc"));
            File.Delete(Path.ChangeExtension(module, ".blc"));
            Require(Run(Path.ChangeExtension(entry, ".blc")) == expected, "Linked bytecode exception did not propagate.");
        });

        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("Dim total As Integer = 1");
        session.Submit("Try\n    Throw \"oops\"\nCatch err\n    total = total + 2\nFinally\n    total = total + 3\nEnd Try");
        session.Submit("Print total");
        Require(Normalize(output.ToString()) == "6\n", "Interactive session failed to apply structured exception handling.");
    }

    private static string Normalize(string value) => value.Replace("\r\n", "\n");

    private static string Run(string path)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        return Normalize(output.ToString());
    }

    private static void WithFiles(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-exceptions-");
        try { action(directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
