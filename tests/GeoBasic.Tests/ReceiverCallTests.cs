using GeoBasic.Core;

internal static class ReceiverCallTests
{
    public static void InteractiveBindings()
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("Dim text = \"value\"\nPrint text.Len()");
        ExpectError(() => session.Submit("Function Len(text As String) As Integer\nReturn 10\nEnd Function"), "already uses");
        session.Submit("Dim values = New Integer[0]\nPrint values.Append(1).Length");
        ExpectError(() => session.Submit("Function Append(values As Integer[], n As Integer) As Integer\nReturn 7\nEnd Function"), "already uses");
        session.Submit("Print text.Len()\nPrint values.Append(1).Length");
        AssertOutput(output, "5\n1\n5\n1");
    }

    public static void Modules()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-receiver-calls-");
        try
        {
            var modulePath = Path.Combine(directory.FullName, "Helpers.bas");
            var compiledPath = Path.ChangeExtension(modulePath, ".blc");
            var entryPath = Path.Combine(directory.FullName, "entry.bas");
            File.WriteAllText(modulePath, """
                Module Helpers
                    Function Twice(value As Integer) As Integer
                        Return value * 2
                    End Function
                    Function Apply(value As Integer) As Integer
                        Return value.Twice()
                    End Function
                    Class Worker
                        Public Function Apply(value As Integer) As Integer
                            Return value.Twice()
                        End Function
                    End Class
                    Function TextLength(value As String) As Integer
                        Return value.Len()
                    End Function
                End Module
                """);
            File.WriteAllText(entryPath, """
                Import Helpers
                Function Twice(value As Integer) As Integer
                    Return value * 3
                End Function
                Function Len(value As String) As Integer
                    Return 99
                End Function
                Dim value = 5
                Dim worker = New Helpers.Worker()
                Print value.Twice()
                Print Helpers.Apply(value)
                Print worker.Apply(value)
                Print Helpers.TextLength("test")
                """);
            using var output = new StringWriter();
            BasicEngine.RunFile(entryPath, output);
            AssertOutput(output, "15\n10\n10\n4");
            BasicEngine.CompileFile(modulePath, compiledPath);
            File.Delete(modulePath);
            output.GetStringBuilder().Clear();
            BasicEngine.RunFile(entryPath, output);
            AssertOutput(output, "15\n10\n10\n4");
            var entryCompiledPath = Path.ChangeExtension(entryPath, ".blc");
            BasicEngine.CompileFile(entryPath, entryCompiledPath);
            File.Delete(entryPath);
            File.Delete(compiledPath);
            output.GetStringBuilder().Clear();
            BasicEngine.RunFile(entryCompiledPath, output);
            AssertOutput(output, "15\n10\n10\n4");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void AssertOutput(StringWriter output, string expected)
    {
        string actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        if (actual != expected)
            throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
    }

    private static void ExpectError(Action action, string expected)
    {
        try
        {
            action();
        }
        catch (BasicException ex) when (ex.Message.Contains(expected, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        throw new InvalidOperationException($"Expected BASIC error containing '{expected}'.");
    }
}
