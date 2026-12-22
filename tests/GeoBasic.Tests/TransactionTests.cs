using GeoBasic.Core;

internal static class TransactionTests
{
    public static void ExecutionParity()
    {
        const string source = """
            Class Station
                Public Distance As Integer
                Public NextStation As Station
                Private stored As Integer
                Public Property Validated As Integer
                    Get
                        Return Me.stored
                    End Get
                    Set
                        Me.stored = Value
                        Me.Distance = Value
                        If Value < 0 Then
                            Throw "invalid distance"
                        End If
                    End Set
                End Property
            End Class
            Function SuccessfulReturn(station As Station) As Integer
                Transaction
                    station.Distance = station.Distance + 1
                    Print "return committed"
                    Return station.Distance
                End Transaction
            End Function
            Dim station = New Station()
            station.Distance = 10
            station.NextStation = station
            Dim sameStation = station
            Dim numbers = New Integer[2]
            numbers[0] = 3
            Dim sameNumbers = numbers
            Dim values = New List(Of Integer)()
            values.Add(5)
            values.Add(6)
            Dim lookup = New Dictionary(Of String,Integer)()
            lookup.Add("Bath", 1)
            lookup.Add("Bristol", 2)
            Dim balance = 1
            Try
                Transaction
                    balance = 99
                    station.Distance = 99
                    numbers[0] = 99
                    values.RemoveAt(0)
                    values.Add(99)
                    lookup.Remove("Bath")
                    lookup["Bristol"] = 99
                    lookup.Add("Taunton", 3)
                    Print "discard outer"
                    Transaction
                        sameStation.Distance = 88
                        sameNumbers[0] = 88
                        Print "discard nested"
                    End Transaction
                    Throw "abort"
                End Transaction
            Catch err
                Print err.Message
            End Try
            Print balance
            Print sameStation.Distance
            Print sameStation.NextStation = station
            Print sameNumbers[0]
            Print values[0]
            Print values[1]
            For Each entry In lookup
                Print entry.Key & ":" & ToStr(entry.Value)
            Next
            Transaction
                balance = 2
                Print "before nested"
                Try
                    Transaction
                        balance = 3
                        Print "discard inner"
                        station.Validated = -1
                    End Transaction
                Catch err
                    Print err.Message
                    Print balance
                    Print station.Distance
                    Print station.Validated
                End Try
                Transaction
                    balance = 4
                    Print "inner committed"
                End Transaction
                Try
                    Throw "handled"
                Catch err
                    Print err.Message
                End Try
                Print ""
                Print balance
            End Transaction
            Print balance
            Print SuccessfulReturn(station)
            Print station.Distance
            """;
        WithProgram(source, (path, compiled) =>
        {
            foreach (var entry in new[] { path, compiled })
                RequireOutput(Run(entry), ["abort", "1", "10", "True", "3", "5", "6", "Bath:1", "Bristol:2",
                    "before nested", "invalid distance", "2", "10", "0", "inner committed", "handled", "",
                    "4", "4", "return committed", "11", "11"]);
        });
    }

    public static void EffectRestrictions()
    {
        WithDirectory(directory =>
        {
            var target = Path.Combine(directory, "must-not-exist.txt").Replace('\\', '/');
            string source = $$"""
                Sub WriteExternal()
                    WriteText("{{target}}", "blocked")
                End Sub
                Class Model
                    Public Value As String
                End Class
                Dim model = New Model()
                model.Value = "before"
                Dim window = New UIWindow("Bindings", "Headless")
                Dim label = New UIElement("Label", "label")
                label.Bind(model, "Value")
                window.Add(label)
                window.Show()
                Transaction
                    model.Value = "committed"
                    Print HttpBearerAuth("token")
                End Transaction
                window.Refresh()
                Print label.Text
                Try
                    Transaction
                        model.Value = "discarded"
                        Print "discard file"
                        WriteExternal()
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                Print FileExists("{{target}}")
                Print model.Value
                Try
                    Transaction
                        Print FileExists("{{target}}")
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                Try
                    Transaction
                        Print HttpGet("http://127.0.0.1:1/")
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                Dim server = New MCPServer("http://127.0.0.1:1/mcp")
                Try
                    Transaction
                        Dim tools = server.Tools
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                server.Close()
                Try
                    Transaction
                        Print ReadLine()
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                Print ReadLine()
                Try
                    Transaction
                        label.Text = "blocked"
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                Print label.Text
                window.Close()
                """;
            var path = Path.Combine(directory, "effects.bas");
            var compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            string[] expected = ["Bearer token", "committed", "True", "False", "committed",
                "True", "True", "True", "True", "input", "True", "committed"];
            foreach (var entry in new[] { path, compiled })
            {
                using var input = new StringReader("input\n");
                RequireOutput(Run(entry, input), expected);
                if (File.Exists(target)) throw new InvalidOperationException("Transaction delivered a forbidden file write.");
            }
        });
    }

    public static void AsyncIsolation()
    {
        WithDirectory(directory =>
        {
            string gate = Path.Combine(directory, "gate.txt").Replace('\\', '/');
            string source = $$"""
                Sub Sender()
                    While Not FileExists("{{gate}}")
                    End While
                End Sub
                Sub Finished(result As Integer?)
                    Print "worker finished"
                End Sub
                Dim count = 0
                Try
                    Transaction
                        count = 1
                        Async(Sender As Integer?, Finished)
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                Print count
                Async(Sender As Integer?, Finished)
                Try
                    Transaction
                        count = 2
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                Print count
                WriteText("{{gate}}", "release")
                """;
            var path = Path.Combine(directory, "async-transaction.bas");
            var compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            foreach (var entry in new[] { path, compiled })
            {
                File.Delete(gate);
                RequireOutput(Run(entry), ["True", "0", "True", "0", "worker finished"]);
            }
        });
    }

    public static void SessionAndDeliveryFailure()
    {
        using var output = new FailingWriter();
        using var session = new BasicSession(output);
        session.Submit("Dim balance = 1");
        ExpectError(() => session.Submit("""
            Transaction
                balance = 2
                Print "discarded"
                Throw "rollback"
            End Transaction
            """), "rollback");
        session.Submit("Print balance");
        output.FailNext = true;
        ExpectError(() => session.Submit("""
            Transaction
                balance = 3
                Print "delivery"
            End Transaction
            """), "Transaction committed, but output delivery failed");
        session.Submit("Print balance");
        RequireOutput(output.ToString(), ["1", "3"]);
    }

    public static void AbandonedWaitIsolation()
    {
        const string source = """
            Function Sender() As String
                Return ReadLine()
            End Function
            Sub Finished(result As String)
                Print "unexpected handler"
            End Sub
            Try
                Wait(Sender As String, Finished, Seconds(1))
            Catch err
                Print InStr(err.Message, "timed out") > 0
            End Try
            Try
                Transaction
                    Print "unexpected transaction"
                End Transaction
            Catch err
                Print InStr(err.Message, "Transaction") > 0
            End Try
            """;
        WithProgram(source, (path, compiled) =>
        {
            foreach (var entry in new[] { path, compiled })
            {
                using var release = new ManualResetEventSlim();
                using var reader = new BlockingReader(release);
                try
                {
                    RequireOutput(Run(entry, reader), ["True", "True"]);
                    if (!reader.Started)
                        throw new InvalidOperationException("The Wait sender never entered its input routine.");
                }
                finally
                {
                    release.Set();
                    if (reader.Started && !reader.WaitForExit())
                        throw new InvalidOperationException("The abandoned input reader failed to return.");
                }
            }
        });
    }

    private sealed class FailingWriter : StringWriter
    {
        internal bool FailNext { get; set; }
        public override void WriteLine(string? value)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new IOException("simulated output failure");
            }
            base.WriteLine(value);
        }
    }

    private sealed class BlockingReader(ManualResetEventSlim release) : StringReader("")
    {
        private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Started => started.Task.IsCompleted;
        internal bool WaitForExit() => exited.Task.Wait(TimeSpan.FromSeconds(5));
        public override string ReadLine()
        {
            started.TrySetResult();
            try { return release.Wait(TimeSpan.FromSeconds(10)) ? "released" : "timeout"; }
            finally { exited.TrySetResult(); }
        }
    }

    private static void ExpectError(Action action, string message)
    {
        try { action(); }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected a transaction diagnostic containing '{message}'.");
    }

    private static string Run(string path, TextReader? input = null)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output, input);
        return output.ToString();
    }

    private static void RequireOutput(string actual, string[] expected)
    {
        if (actual.ReplaceLineEndings("\n") != string.Join("\n", expected) + "\n")
            throw new InvalidOperationException($"Unexpected transaction output:\n{actual}\nExpected:\n{string.Join("\n", expected)}");
    }

    private static void WithProgram(string source, Action<string, string> test) => WithDirectory(directory =>
    {
        var path = Path.Combine(directory, "main.bas");
        var compiled = Path.ChangeExtension(path, ".blc");
        File.WriteAllText(path, source);
        BasicEngine.CompileFile(path, compiled);
        test(path, compiled);
    });

    private static void WithDirectory(Action<string> test)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-transaction-");
        try { test(directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }
}
