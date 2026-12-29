using GeoBasic.Core;

internal static class WaitRuntimeTests
{
    public static void WaitOrderingAndFailures()
    {
        const string program = """
            Function Number(value As Integer) As Integer
                Print "sender"
                Return value + 1
            End Function
            Sub Received(value As Double)
                Print value
                Print "handler finished"
            End Sub
            Class Worker
                Public Function Work() As Integer
                    Return 8
                End Function
                Public Sub Done(value As Integer)
                    Print value * 2
                End Sub
            End Class
            Sub Failed(value As Integer)
                Throw "handler failed"
            End Sub
            Function Fail() As Integer
                Throw "sender failed"
            End Function
            Wait(Number(40) As Double, Received)
            Print "caller resumed"
            Dim worker = New Worker()
            Wait(worker.Work() As Integer, worker.Done, Seconds(2))
            Try
                Wait(Number(0) As Integer, Failed, 2.5)
            Catch err
                Print err.Message
            End Try
            Try
                Wait(Fail As Integer, Failed, 2)
            Catch err
                Print err.Message
            End Try
            """;
        ForBoth(program, output => RequireLines(output, "sender", "41", "handler finished", "caller resumed", "16",
            "sender", "handler failed", "sender failed"));

        const string genericAndNative = """
            Sub Done(value As Integer)
                Print value
            End Sub
            Function Send(Of T)(value As T) As T
                Return value
            End Function
            Wait(Send(Of Integer)(12) As Integer, Done)
            Wait(JsonDeserialize(Of Integer)("21") As Integer, Done, 2)
            """;
        ForBoth(genericAndNative, output => RequireLines(output, "12", "21"));

        try
        {
            BasicEngine.Check("""
                Function Work() As Integer
                    Return 1
                End Function
                Sub Done(value As Integer)
                End Sub
                Wait(Work As Integer, Done, "invalid")
                """);
            throw new InvalidOperationException("Expected a Wait timeout type error.");
        }
        catch (BasicException error) when (error.Message.Contains("Wait timeout", StringComparison.OrdinalIgnoreCase)) { }
    }

    public static void TimeoutAndIsolation()
    {
        const string program = """
            Function Fast() As Integer
                Return 42
            End Function
            Function Slow() As Integer
                While True
                End While
                Return 1
            End Function
            Class Gate
                Public Property Released As Boolean
                Public Function Background() As Integer
                    While Not Me.Released
                    End While
                    Return 1
                End Function
            End Class
            Sub Done(value As Integer)
                Print value
            End Sub
            Sub SlowHandler(value As Integer)
                While True
                End While
            End Sub
            Dim gate = New Gate()
            Async(gate.Background() As Integer, Done)
            Try
                Wait(Slow As Integer, Done, Seconds(0.1))
            Catch err
                Print err.Message
            End Try
            Try
                Wait(Fast As Integer, SlowHandler, Seconds(0.1))
            Catch err
                Print err.Message
            End Try
            Try
                Wait(Fast As Integer, Done, -1)
            Catch err
                Print err.Message
            End Try
            Wait(Fast As Integer, Done)
            Print "resumed"
            gate.Released = True
            """;
        ForBoth(program, output => RequireLines(output, "Wait timed out.", "Wait timed out.",
            "Wait timeout must be a positive finite Duration or number of seconds within the supported range.",
            "42", "resumed", "1"));
    }

    public static void PreparedProgramLifetime()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-prepared-");
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            string path = Path.Combine(directory.FullName, "main.bas");
            File.WriteAllText(path, """
                Sub Received(value As String)
                    Print value
                End Sub
                Try
                    Wait(ReadLine() As String, Received, Seconds(0.5))
                Catch problem
                    Print problem.Message
                End Try
                """);
            var image = BasicEngine.ReadProgramImage(path);
            File.Delete(path);
            var program = BasicEngine.PrepareCompiledProgram(image, path);
            using var output = new StringWriter();
            foreach (string line in new[] { "first", "second" })
            {
                using var reader = new StringReader(line);
                if (!program.Run(output, reader, new BasicCommand()))
                    throw new InvalidOperationException("A completed sender should allow reuse.");
            }

            // Simulate a native input call that cannot observe cancellation. The
            // application catches the timeout and returns a valid response anyway.
            using var blocked = new BlockedReader(release.Task);
            if (program.Run(output, blocked, new BasicCommand()))
                throw new InvalidOperationException("A pending sender must prevent process reuse.");
            RequireLines(output.ToString(), "first", "second", "Wait timed out.");
        }
        finally
        {
            release.TrySetResult("late");
            directory.Delete(recursive: true);
        }
    }

    private sealed class BlockedReader(Task<string> release) : TextReader
    {
        public override string ReadLine() => release.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    private static void ForBoth(string source, Action<string> verify)
    {
        using (var output = new StringWriter())
        {
            BasicEngine.Run(source, output);
            verify(output.ToString());
        }
        var directory = Directory.CreateTempSubdirectory("geobasic-wait-");
        try
        {
            string path = Path.Combine(directory.FullName, "main.bas");
            string compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            using var output = new StringWriter();
            BasicEngine.RunFile(compiled, output);
            verify(output.ToString());
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void RequireLines(string output, params string[] expected)
    {
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (!lines.SequenceEqual(expected))
            throw new InvalidOperationException("Unexpected Wait output: " + output);
    }
}
