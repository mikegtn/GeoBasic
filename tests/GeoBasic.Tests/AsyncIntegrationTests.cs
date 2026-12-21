using GeoBasic.Core;

internal static class AsyncIntegrationTests
{
    public static void CompiledModulesAndReceiver()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-async-modules-");
        string gate = Path.Combine(directory.FullName, "gate.txt");
        try
        {
            string module = Path.Combine(directory.FullName, "Workers.bas");
            string compiledModule = Path.ChangeExtension(module, ".blc");
            string entry = Path.Combine(directory.FullName, "main.bas");
            string compiledEntry = Path.ChangeExtension(entry, ".blc");
            string gateLiteral = gate.Replace("\"", "\"\"");
            File.WriteAllText(module, $$"""
                Module Workers
                    Function Fetch() As Integer
                        While Not FileExists("{{gateLiteral}}")
                        End While
                        Return 42
                    End Function
                End Module
                """);
            File.WriteAllText(entry, $$"""
                Import Workers
                Class Receiver
                    Public Property Name As String
                    Public Sub New(name As String)
                        Me.Name = name
                    End Sub
                    Public Sub Receive(value As Integer?)
                        Print Me.Name & ":" & ToStr(value)
                    End Sub
                End Class
                Dim target = New Receiver("original")
                Async(Workers.Fetch As Integer?, target.Receive)
                target = New Receiver("replacement")
                Print "caller"
                WriteText("{{gateLiteral}}", "release")
                """);

            CheckRun(entry);
            BasicEngine.CompileFile(module, compiledModule);
            File.Delete(module);
            CheckRun(entry);
            BasicEngine.CompileFile(entry, compiledEntry);
            File.Delete(compiledModule);
            File.Delete(entry);
            CheckRun(compiledEntry);

            void CheckRun(string path)
            {
                File.Delete(gate);
                using var output = new StringWriter();
                var run = Task.Run(() => BasicEngine.RunFile(path, output));
                try
                {
                    run.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
                }
                catch (TimeoutException)
                {
                    // Release the sender even if a regression made Async synchronous.
                    File.WriteAllText(gate, "release after timeout");
                    run.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                    throw;
                }
                string actual = output.ToString().Replace("\r\n", "\n");
                if (actual != "caller\noriginal:42\n")
                    throw new InvalidOperationException($"Unexpected asynchronous execution trace:\n{actual}");
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
