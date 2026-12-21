using GeoBasic.Core;

internal static class AsyncRuntimeTests
{
    public static void ResultsAndFailures()
    {
        const string results = """
            Sub Work()
                Print "worked"
            End Sub
            Function Number() As Integer
                Return 21
            End Function
            Function Missing() As Integer?
                Return Nothing
            End Function
            Sub Receive(value As Integer?)
                Print value
            End Sub
            Sub Widen(value As Double)
                Print value / 2.0
            End Sub
            Async(Work As Integer?, Receive)
            Async(Missing As Integer?, Receive)
            Async(Number As Integer?, Receive)
            Async(Number As Double, Widen)
            """;
        ForBoth(results, run =>
        {
            using var output = new StringWriter();
            run(output, TextReader.Null);
            Require(Lines(output).Order().SequenceEqual(new[] { "Nothing", "Nothing", "10.5", "21", "worked" }.Order()),
                "Expected two Nothing results, one numeric result, a widened Double, and work performed by the Sub.");
        });

        const string failures = """
            Function Work() As Integer
                Throw "sender failed"
            End Function
            Sub Receive(value As Integer)
                Print "unexpected handler"
            End Sub
            Try
                Async(Work As Integer, Receive)
                Dim deadline = UtcNow() + Seconds(5)
                While UtcNow() < deadline
                End While
                Throw "completion not dispatched"
            Catch error
                Print error.Message
            End Try
            """;
        ForBoth(failures, run =>
        {
            using var output = new StringWriter();
            run(output, TextReader.Null);
            Require(Lines(output).SequenceEqual(new[] { "sender failed" }), "Expected a sender error to reach the active Catch without invoking the handler.");
        });

        const string handlerFailure = """
            Function Work() As Integer
                Return 4
            End Function
            Sub Receive(value As Integer)
                Throw "handler failed"
            End Sub
            Async(Work As Integer, Receive)
            """;
        ForBoth(handlerFailure, run => ExpectError(() => run(TextWriter.Null, TextReader.Null), "handler failed"));
    }

    public static void NestedAndSession()
    {
        const string nested = """
            Function First() As Integer
                Return 1
            End Function
            Function Second() As Integer
                Return 2
            End Function
            Sub NextJob(value As Integer)
                Print value
            End Sub
            Sub FirstHandler(value As Integer)
                Print value
                Async(Second As Integer, NextJob)
                Print "first handler complete"
            End Sub
            Async(First As Integer, FirstHandler)
            """;
        string[] expected = ["1", "first handler complete", "2"];
        ForBoth(nested, run =>
        {
            using var output = new StringWriter();
            run(output, TextReader.Null);
            Require(Lines(output).SequenceEqual(expected), "Nested callbacks must drain serially after the current handler has returned.");
        });
        using (var output = new StringWriter())
        {
            var session = new BasicSession(output);
            session.Submit(nested);
            session.Submit("Print \"next submission\"");
            Require(Lines(output).SequenceEqual([.. expected, "next submission"]), "A session submission must finish scheduled handlers before returning.");
        }

        const string cancellation = """
            Sub Work()
                While True
                    Print "tick"
                End While
            End Sub
            Sub Receive(value As Integer?)
                Print "unexpected handler"
            End Sub
            Async(Work As Integer?, Receive)
            Dim wake = ReadLine()
            Throw "main failed"
            """;
        ForBoth(cancellation, run =>
        {
            using var gate = new ManualResetEventSlim();
            using var output = new TickWriter(gate);
            using var input = new GateReader(gate);
            ExpectError(() => run(output, input), "main failed");
            int ticks = output.Ticks;
            Require(ticks > 0, "The worker did not start before the main failure.");
            Thread.Sleep(50);
            Require(output.Ticks == ticks && output.ToString() == "", "Cancellation must stop the worker and suppress its pending handler.");
        });
    }

    private sealed class GateReader(ManualResetEventSlim gate) : StringReader("")
    {
        public override string ReadLine() => gate.Wait(TimeSpan.FromSeconds(5)) ? "ready" :
            throw new InvalidOperationException("Expected the Async sender to execute while the main program was running.");
    }

    private sealed class TickWriter(ManualResetEventSlim gate) : StringWriter
    {
        private int ticks;
        public int Ticks => Volatile.Read(ref ticks);

        public override void WriteLine(string? value)
        {
            if (value == "tick")
            {
                Interlocked.Increment(ref ticks);
                gate.Set();
            }
            else
                base.WriteLine(value);
        }
    }

    private static void ForBoth(string source, Action<Action<TextWriter, TextReader>> test)
    {
        test((output, input) => BasicEngine.Run(source, output, input));
        var directory = Directory.CreateTempSubdirectory("geobasic-async-");
        try
        {
            string sourcePath = Path.Combine(directory.FullName, "main.bas");
            string compiledPath = Path.ChangeExtension(sourcePath, ".blc");
            File.WriteAllText(sourcePath, source);
            BasicEngine.CompileFile(sourcePath, compiledPath);
            test((output, input) => BasicEngine.RunFile(compiledPath, output, input));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string[] Lines(StringWriter output) =>
        output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static void ExpectError(Action run, string message)
    {
        try { run(); }
        catch (BasicException error) when (error.Message == message) { return; }
        throw new InvalidOperationException($"Expected BASIC error '{message}'.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
