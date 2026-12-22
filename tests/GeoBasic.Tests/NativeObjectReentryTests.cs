using GeoBasic.Core;

internal static class NativeObjectReentryTests
{
    internal static void ExecutionParity()
    {
        // Five primitive parameters force the non-inlined span invocation.
        // The recursive method enters the same native argument site while its
        // caller's first argument is already evaluated and must remain intact.
        const string source = """
            Function Combine(a As Integer, b As Integer, c As Integer, d As Integer, e As Integer) As Integer
                Return a + b + c + d + e
            End Function
            Class Recursive
                Public Function Work(n As Integer) As Integer
                    If n = 0 Then
                        Return 0
                    End If
                    Return Combine(n, Me.Work(n - 1), n + 1, n + 2, n + 3)
                End Function
            End Class
            Dim item = New Recursive()
            Print item.Work(3)
            Print item.Work(4)
            Print item.Work(255)
            Try
                Print item.Work(256)
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
            End Try
            Print item.Work(1)
            """;
        var directory = Directory.CreateTempSubdirectory("geobasic-object-reentry-");
        try
        {
            var path = Path.Combine(directory.FullName, "main.bas");
            var compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            foreach (var file in new[] { path, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(file, output);
                if (output.ToString().Replace("\r\n", "\n").TrimEnd('\n') !=
                    "42\n64\n132090\nRoutine nesting limit of 256 exceeded.\n9\n30\n10")
                    throw new InvalidOperationException("Reentrant method corrupted its caller's native arguments: " + output);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
