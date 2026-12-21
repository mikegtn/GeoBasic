using GeoBasic.Core;

internal static class AsyncSenderTests
{
    public static void ParameterizedAndBound()
    {
        WithDirectory(directory =>
        {
            string gate = Path.Combine(directory, "gate.txt");
            string source = Path.Combine(directory, "calls.bas");
            string compiled = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, $$"""
                Type Packet
                    Value As Integer
                End Type
                Interface IWorker
                    Function Calculate(packet As Packet, path As String) As Integer
                End Interface
                Class Worker Implements IWorker
                    Public Property Value As Integer
                    Public Function Calculate(packet As Packet, path As String) As Integer
                        While Not FileExists(path)
                        End While
                        Me.Value = Me.Value + packet.Value
                        Return Me.Value
                    End Function
                    Public Sub Done(value As Integer)
                        Print ToStr(value) & ":" & ToStr(Me.Value)
                    End Sub
                End Class
                Function SelectWorker(work As IWorker) As IWorker
                    Print "receiver"
                    Return work
                End Function
                Function SelectPacket(packet As Packet) As Packet
                    Print "argument"
                    Return packet
                End Function
                Dim original = New Worker()
                original.Value = 10
                Dim work As IWorker = original
                Dim packet As Packet
                packet.Value = 32
                Async(SelectWorker(work).Calculate(SelectPacket(packet), "{{gate}}") As Integer, original.Done)
                work = New Worker()
                packet.Value = 99
                Print "caller"
                WriteText("{{gate}}", "ready")
                """);
            BasicEngine.CompileFile(source, compiled);
            foreach (string path in new[] { source, compiled })
            {
                File.Delete(gate);
                using var output = new StringWriter();
                var run = Task.Run(() => BasicEngine.RunFile(path, output));
                try { run.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(); }
                catch (TimeoutException)
                {
                    File.WriteAllText(gate, "release on timeout");
                    run.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                    throw;
                }
                RequireLines(output, ["receiver", "argument", "caller", "42:42"]);
            }
        });
    }

    public static void ValidationAndModules()
    {
        WithDirectory(directory =>
        {
            string module = Path.Combine(directory, "Workers.bas");
            string entry = Path.Combine(directory, "main.bas");
            string compiledModule = Path.ChangeExtension(module, ".blc");
            string compiledEntry = Path.ChangeExtension(entry, ".blc");
            File.WriteAllText(module, """
                Module Workers
                    Function Echo(Of T)(value As T) As T
                        Return value
                    End Function
                    Class Worker
                        Public Function Mirror(Of T)(value As T) As T
                            Return value
                        End Function
                    End Class
                    Function Add(left As Integer, right As Integer) As Integer
                        Return left + right
                    End Function
                    Sub PrintResult(value As Integer)
                        Print value
                    End Sub
                    Sub Launch(value As Integer)
                        Async(Add(value, 1) As Integer, PrintResult)
                        Dim worker = New Worker()
                        Async(worker.Mirror(value + 2) As Integer, PrintResult)
                    End Sub
                    Sub Notify(message As String)
                        Print message
                    End Sub
                End Module
                """);
            File.WriteAllText(entry, """
                Import Workers
                Sub OnInteger(value As Integer)
                    Print value
                End Sub
                Sub OnNothing(value As Integer?)
                    Print value
                End Sub
                Dim worker = New Workers.Worker()
                Async(Workers.Add(10, 20) As Integer, OnInteger)
                Async(Workers.Echo(31) As Integer, OnInteger)
                Async(worker.Mirror(Of Integer)(32) As Integer, OnInteger)
                Async(Workers.Notify("worker") As Integer?, OnNothing)
                Async("test".Len() As Integer, OnInteger)
                Workers.Launch(50)
                """);

            CheckRun(entry);
            BasicEngine.CompileFile(module, compiledModule);
            File.Delete(module);
            CheckRun(entry);
            BasicEngine.CompileFile(entry, compiledEntry);
            File.Delete(compiledModule);
            File.Delete(entry);
            CheckRun(compiledEntry);

            static void CheckRun(string path)
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                var lines = Lines(output).Order().ToArray();
                string[] expected = ["30", "31", "32", "4", "51", "52", "Nothing", "worker"];
                if (!lines.SequenceEqual(expected.Order()))
                    throw new InvalidOperationException($"Unexpected sender output from {path}: {output}");
            }
        });

        ExpectError("""
            Function Sender(value As Integer) As Integer
                Return value
            End Function
            Sub Done(value As Integer)
            End Sub
            Async(Sender("bad") As Integer, Done)
            """, "expects Integer, but received String");
        ExpectError("""
            Class Worker
                Private Function Sender(value As Integer) As Integer
                    Return value
                End Function
            End Class
            Sub Done(value As Integer)
            End Sub
            Dim worker = New Worker()
            Async(worker.Sender(1) As Integer, Done)
            """, "private");
        ExpectError("""
            Class Worker
                Public Sub Sender(value As Integer)
                End Sub
            End Class
            Sub Done(value As Integer)
            End Sub
            Dim worker = New Worker()
            Async(worker.Sender(1) As Integer, Done)
            """, "Async sender result");
    }

    public static void SharedCollections()
    {
        WithDirectory(directory =>
        {
            string source = Path.Combine(directory, "collections.bas");
            string compiled = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, """
                Sub Fill(values As List(Of Integer), lookup As Dictionary(Of Integer,Integer), offset As Integer)
                    For i As Integer = offset To offset + 199
                        values.Add(i)
                        lookup.Add(i, i)
                    Next
                End Sub
                Class Results
                    Public Property Completed As Integer
                    Public Property Values As List(Of Integer)
                    Public Property Lookup As Dictionary(Of Integer,Integer)
                    Public Sub Done(value As Integer?)
                        Me.Completed = Me.Completed + 1
                        If Me.Completed = 4 Then
                            Print Me.Values.Count
                            Print Me.Lookup.Count
                        End If
                    End Sub
                End Class
                Dim result = New Results()
                result.Values = New List(Of Integer)()
                result.Lookup = New Dictionary(Of Integer,Integer)()
                Async(Fill(result.Values, result.Lookup, 0) As Integer?, result.Done)
                Async(Fill(result.Values, result.Lookup, 200) As Integer?, result.Done)
                Async(Fill(result.Values, result.Lookup, 400) As Integer?, result.Done)
                Async(Fill(result.Values, result.Lookup, 600) As Integer?, result.Done)
                """);
            BasicEngine.CompileFile(source, compiled);
            foreach (string path in new[] { source, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                RequireLines(output, ["800", "800"]);
            }
        });
    }

    private static string[] Lines(StringWriter output) =>
        output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static void RequireLines(StringWriter output, string[] expected)
    {
        if (!Lines(output).SequenceEqual(expected))
            throw new InvalidOperationException($"Unexpected trace: {output}");
    }

    private static void WithDirectory(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-async-sender-");
        try { action(directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }

    private static void ExpectError(string source, string diagnostic)
    {
        try { BasicEngine.Check(source); }
        catch (BasicException error) when (error.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected diagnostic '{diagnostic}'.");
    }
}
