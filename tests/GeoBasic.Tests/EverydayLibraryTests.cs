using GeoBasic.Core;

/// <summary>Command-line arguments and exit codes, added in 0.48.</summary>
internal static class EverydayLibraryTests
{
    internal static void Run()
    {
        ReadingArguments();
        ExitCodes();
        SessionArguments();
    }

    internal static void ReadingArguments()
    {
        const string program = """
            Function Joined(values As String[]) As String
                Dim text = ""
                For Each value In values
                    text &= "[" & value & "]"
                Next value
                Return text
            End Function

            Class Reader
                Public Function Count() As Integer
                    Return Arguments().Length
                End Function
            End Class

            Function InBackground() As String
                Return Joined(Arguments())
            End Function

            Sub Finished(text As String)
                Print text
            End Sub

            Dim given = Arguments()
            Print given.Length
            Print Joined(given)
            Print New Reader().Count()
            If given.Length > 0 Then
                given[0] = "changed"
            End If
            Print Joined(Arguments())
            Wait(InBackground() As String, Finished)
            Transaction
                Print Arguments().Length
            End Transaction
            """;
        CheckProgram(program, "0\n\n0\n\n\n0");
        CheckProgram(program, "4\n[Bath Spa][][--help][é✓]\n4\n[Bath Spa][][--help][é✓]\n[Bath Spa][][--help][é✓]\n4",
            ["Bath Spa", "", "--help", "é✓"]);

        // A routine or variable of the program's own keeps working.
        CheckProgram("""
            Function Arguments() As Integer
                Return 3
            End Function
            Dim arguments = Arguments() + 1
            Print arguments
            """, "4", ["ignored"]);
        Reject("Print Arguments(1).Length", "'Arguments' expects 0 arguments, but received 1.");
        Reject("Dim count As Integer = Arguments()", "String[]");
    }

    internal static void ExitCodes()
    {
        CheckProgram("Print 1", "1", exitCode: 0);
        CheckProgram("""
            SetExitCode(3)
            Print "still running"
            """, "still running", exitCode: 3);
        CheckProgram("""
            Sub Report(code As Integer)
                SetExitCode(code)
            End Sub
            Report(255)
            Try
                SetExitCode(256)
            Catch err
                Print err.Message
            End Try
            Try
                SetExitCode(-1)
            Catch err
                Print err.Message
            End Try
            Report(7)
            """, "SetExitCode expects an Integer between 0 and 255.\nSetExitCode expects an Integer between 0 and 255.",
            exitCode: 7);
        CheckProgram("""
            Function Work() As Integer
                SetExitCode(9)
                Return 1
            End Function
            Sub Finished(value As Integer)
                Print value
            End Sub
            Wait(Work() As Integer, Finished)
            """, "1", exitCode: 9);
        // The caller of the program sees the code even if the work is undone, so a Transaction refuses it.
        CheckProgram("""
            Try
                Transaction
                    SetExitCode(4)
                End Transaction
            Catch err
                Print err.Message
            End Try
            """, "SetExitCode is unavailable inside a Transaction.", exitCode: 0);
        Reject("SetExitCode()", "'SetExitCode' expects 1 arguments, but received 0.");
        Reject("SetExitCode(\"1\")", "expects Integer for argument 1, but received String");
        Reject("Print SetExitCode(1)", "");
    }

    internal static void SessionArguments()
    {
        using var output = new StringWriter();
        using var session = new BasicSession(output);
        session.Submit("Print Arguments().Length");
        if (session.ExitCode != 0)
            throw new InvalidOperationException("A new session must have an exit code of 0.");
        session.Submit("SetExitCode(5)");
        session.Submit("Print 2");
        if (session.ExitCode != 5)
            throw new InvalidOperationException("A session must keep the exit code its statements set.");
        CheckOutput(output, "0\n2");
        session.Reset();
        if (session.ExitCode != 0)
            throw new InvalidOperationException("Reset must clear the exit code.");
    }

    private static void CheckProgram(string program, string expected, string[]? arguments = null, int exitCode = 0)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-library-");
        try
        {
            string source = Path.Combine(directory.FullName, "library.bas");
            string artifact = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, program);
            BasicEngine.CompileFile(source, artifact);
            foreach (string path in new[] { source, artifact })
            {
                using var output = new StringWriter();
                var command = new BasicCommand(arguments ?? []);
                BasicEngine.RunFile(path, output, command: command);
                CheckOutput(output, expected);
                if (command.ExitCode != exitCode)
                    throw new InvalidOperationException($"Expected exit code {exitCode}, received {command.ExitCode}:\n{program}");
            }
        }
        finally { directory.Delete(true); }
    }

    private static void CheckOutput(StringWriter output, string expected)
    {
        string actual = output.ToString().ReplaceLineEndings("\n");
        if (actual != expected + "\n")
            throw new InvalidOperationException($"Expected:\n{expected}\nReceived:\n{actual}");
    }

    private static void Reject(string source, string message)
    {
        try { BasicEngine.Check(source); }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        catch (BasicException error)
        {
            throw new InvalidOperationException($"Expected '{message}', received '{error.Message}':\n{source}");
        }
        throw new InvalidOperationException($"Expected an error containing '{message}':\n{source}");
    }
}
