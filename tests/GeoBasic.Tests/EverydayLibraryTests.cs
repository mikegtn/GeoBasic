using GeoBasic.Core;

/// <summary>The command line, random values, number formatting, time zones and optional values, added in 0.48.</summary>
internal static class EverydayLibraryTests
{
    internal static void Run()
    {
        ReadingArguments();
        ExitCodes();
        SessionArguments();
        RandomValues();
        NumberFormatting();
        TimeZones();
        OptionalValues();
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

    internal static void RandomValues()
    {
        CheckProgram("""
            Dim seen = New Dictionary(Of Integer, Integer)()
            For i As Integer = 1 To 6000
                Dim roll = RandomInteger(1, 6)
                If seen.ContainsKey(roll) Then
                    seen[roll] += 1
                Else
                    seen[roll] = 1
                End If
            Next i
            Print seen.Count
            For face As Integer = 1 To 6
                If Not seen.ContainsKey(face) Then
                    Print "missing " & ToStr(face)
                ElseIf seen[face] < 700 Or seen[face] > 1300 Then
                    Print "uneven " & ToStr(face) & ": " & ToStr(seen[face])
                End If
            Next face

            Print RandomInteger(-3, -3)
            Dim negative = False
            Dim positive = False
            For i As Integer = 1 To 200
                Dim wide = RandomInteger(-9223372036854775807 - 1, 9223372036854775807)
                negative = negative Or wide < 0
                positive = positive Or wide > 0
                Dim part = RandomDouble()
                If part < 0 Or part >= 1 Then
                    Print "outside: " & ToStr(part)
                End If
            Next i
            Print negative And positive
            Print RandomDouble() <> RandomDouble()

            Dim key = RandomBytes(32)
            Print key.Length
            Print Len(key.Base64)
            Print BinaryEquals(key, RandomBytes(32))
            Print RandomBytes(0).Length
            Transaction
                Print RandomInteger(4, 4)
            End Transaction
            Try
                Print RandomInteger(2, 1)
            Catch err
                Print err.Message
            End Try
            Try
                Print RandomBytes(-1).Length
            Catch err
                Print err.Message
            End Try
            """, """
            6
            -3
            True
            True
            32
            44
            False
            0
            4
            RandomInteger expects a minimum that is not greater than the maximum.
            RandomBytes expects a count between 0 and 268435456.
            """);
        Reject("Print RandomInteger(6)", "'RandomInteger' expects 2 arguments, but received 1.");
        Reject("Print RandomInteger(1, 6.5)", "expects Integer for argument 2, but received Double");
        Reject("Dim part As Integer = RandomDouble()", "Double");
    }

    internal static void NumberFormatting()
    {
        CheckProgram("""
            Print FormatNumber(1234567.891, "N2")
            Print FormatNumber(1234567, "N0")
            Print FormatNumber(0.1 + 0.2, "F2")
            Print FormatNumber(0.256, "P1")
            Print FormatNumber(7, "000")
            Print FormatNumber(-1234.5, "#,##0.00")
            Print (12.5).FormatNumber("F3")
            Print Round(2.71828, 3)
            Print Round(0.1 + 0.2, 2)
            Print Round(0.125, 2)
            Print Round(0.375, 2)
            Print Round(-1.55, 0)
            Print Round(1250, 2)
            Print Round(2.5)
            Dim fare As Double = 53.599999999999994
            Print fare.Round(2)
            For places As Integer = -1 To 16 Step 17
                Try
                    Print Round(1.5, places)
                Catch err
                    Print err.Message
                End Try
            Next places
            Try
                Print FormatNumber(1.5, "Q9")
            Catch err
                Print err.Message
            End Try
            Try
                Print FormatNumber(1.5, "D3")
            Catch err
                Print err.Message
            End Try
            """, """
            1,234,567.89
            1,234,567
            0.30
            25.6 %
            007
            -1,234.50
            12.500
            2.718
            0.3
            0.12
            0.38
            -2
            1250
            2
            53.6
            Round expects between 0 and 15 decimal places.
            Round expects between 0 and 15 decimal places.
            FormatNumber does not support the format 'Q9' for this number.
            FormatNumber does not support the format 'D3' for this number.
            """);
        Reject("Print Round()", "'Round' expects 1 or 2 arguments, but received 0.");
        Reject("Print Round(1.5, 1.5)", "'Round' expects Integer for argument 2, but received Double.");
        Reject("Print Round(\"1.5\", 1)", "'Round' expects Number for argument 1, but received String.");
        Reject("Print FormatNumber(\"1\", \"N2\")", "'FormatNumber' expects Number for argument 1, but received String.");
        Reject("Dim places As Integer = Round(1.5, 1)", "Double");
    }

    internal static void TimeZones()
    {
        CheckProgram("""
            Sub Show(moment As DateTime)
                Print FormatDateTime(moment, "yyyy-MM-dd HH:mm")
            End Sub

            Const London = "Europe/London"
            Show(MakeDateTime(2026, 7, 1, 8, 30, 0).ToTimeZone(London))
            Show(MakeDateTime(2026, 12, 26, 8, 30, 0).ToTimeZone(London))
            Show(MakeDateTime(2026, 12, 26, 20, 30, 0).ToTimeZone("Asia/Tokyo"))
            Show(MakeDateTime(2026, 7, 1, 9, 30, 0).FromTimeZone(London))
            Show(MakeDateTime(2026, 12, 26, 9, 30, 0).FromTimeZone(London))
            Print FormatDateTime(MakeDateTime(2026, 1, 1, 0, 0, 0).ToTimeZone("Asia/Kolkata"), "HH:mm")

            ' The clocks go back at 02:00 on 25 October, so 01:30 happens twice. The first is used.
            Dim repeated = MakeDateTime(2026, 10, 25, 1, 30, 0).FromTimeZone(London)
            Show(repeated)
            Show(repeated.ToTimeZone(London))
            Show((repeated + Hours(1)).ToTimeZone(London))
            ' They go forward at 01:00 on 29 March, so 01:30 does not happen.
            Try
                Show(MakeDateTime(2026, 3, 29, 1, 30, 0).FromTimeZone(London))
            Catch err
                Print err.Message
            End Try
            Show(MakeDateTime(2026, 3, 29, 2, 0, 0).FromTimeZone(London))
            Try
                Show(UtcNow().ToTimeZone("Europe/Atlantis"))
            Catch err
                Print err.Message
            End Try
            Try
                Show(UtcNow().FromTimeZone(""))
            Catch err
                Print err.Message
            End Try

            Dim moment = UtcNow()
            Print moment.ToTimeZone(LocalTimeZone()).FromTimeZone(LocalTimeZone()) = moment
            Print moment.ToTimeZone("UTC") = moment
            Print TotalHours(MakeDate(2026, 7, 1).ToTimeZone(London) - MakeDate(2026, 7, 1))
            Print Len(LocalTimeZone()) > 0
            """, """
            2026-07-01 09:30
            2026-12-26 08:30
            2026-12-27 05:30
            2026-07-01 08:30
            2026-12-26 09:30
            05:30
            2026-10-25 00:30
            2026-10-25 01:30
            2026-10-25 01:30
            FromTimeZone found that 2026-03-29 01:30:00 does not occur in Europe/London, because the clocks go forward.
            2026-03-29 01:00
            ToTimeZone does not know the time zone 'Europe/Atlantis'. Use a name such as Europe/London.
            FromTimeZone does not know the time zone ''. Use a name such as Europe/London.
            True
            True
            1
            True
            """);
        Reject("Print UtcNow().ToTimeZone()", "'ToTimeZone' expects 2 arguments, but received 1.");
        Reject("Print ToTimeZone(\"now\", \"UTC\")", "expects DateTime for argument 1, but received String");
    }

    internal static void OptionalValues()
    {
        CheckProgram("""
            Sub Sign(key As String, retries As Integer)
                Print "[" & key & "] " & ToStr(retries)
            End Sub

            Dim missing As String?
            Dim present As String? = "key"
            Dim empty As String? = ""
            Dim noCount As Integer?
            Dim count As Integer? = 4
            Sign(ValueOr(missing, "none"), ValueOr(noCount, 3))
            Sign(ValueOr(present, "none"), ValueOr(count, 3))
            Sign(empty.ValueOr("none"), count.ValueOr(3))
            Sign(ValueOr("plain", "none"), ValueOr(7, 3))
            Print ValueOr(Environment("GEOBASIC_NEVER_SET"), "unset")
            Dim values As Integer[]
            Print ValueOr(ArrayLen(values), 0) + 1
            """, """
            [none] 3
            [key] 4
            [] 4
            [plain] 7
            unset
            1
            """);
        Reject("Print ValueOr(Nothing, \"x\")",
            "'ValueOr' expects (String?, String) or (Integer?, Integer), but received (Nothing, String).");
        Reject("Dim text As String?\nPrint ValueOr(text, 3)",
            "'ValueOr' expects (String?, String) or (Integer?, Integer), but received (String?, Integer).");
        Reject("Dim amount As Decimal?\nPrint ValueOr(amount, 1.0)",
            "or (Decimal?, Decimal), but received (Decimal?, Double).");
        Reject("Print ValueOr(1.5, 2.5)", "but received (Double, Double).");
        Reject("Print ValueOr(\"x\")", "'ValueOr' expects 2 arguments, but received 1.");

        // Where a value might be Nothing, the message says what to do about it.
        const string text = " Use ValueOr to supply a String when it is Nothing.";
        const string number = " Use ValueOr to supply an Integer when it is Nothing.";
        Reject("Dim key As String = Environment(\"KEY\")", "Variable 'key' expects String, but received String?." + text);
        Reject("Sub Sign(key As String)\nEnd Sub\nSign(Environment(\"KEY\"))", "but received String?." + text);
        Reject("Print Len(Environment(\"KEY\"))", "but received String?." + text);
        Reject("Print Trim(Environment(\"KEY\"))", "'Trim' expects String for argument 1, but received String?." + text);
        Reject("Print FileExists(Environment(\"KEY\"))", "but received String?." + text);
        Reject("Dim values = New Integer[2]\nDim count As Integer = ArrayLen(values)", "but received Integer?." + number);
        Reject("Dim values = New Integer[2]\nFor i As Integer = 1 To ArrayLen(values)\nNext i", "but received Integer?." + number);
        Reject("Dim values = New Integer[2]\nPrint Sqrt(ArrayLen(values))", "but received Integer?." + number);
        Reject("Dim values = New Integer[2]\nPrint Left(\"abc\", ArrayLen(values))", "but received Integer?." + number);
        Reject("Dim values = New Integer[2]\nDim size As Double = ArrayLen(values)", "but received Integer?." + number);
        Reject("Dim count As Integer = Environment(\"KEY\")", "expects Integer, but received String?.", exact: true);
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
        // This file has Windows line endings when Git checks it out there.
        if (actual != expected.ReplaceLineEndings("\n") + "\n")
            throw new InvalidOperationException($"Expected:\n{expected}\nReceived:\n{actual}");
    }

    private static void Reject(string source, string message, bool exact = false)
    {
        try { BasicEngine.Check(source); }
        catch (BasicException error) when (exact ? error.Message.EndsWith(message, StringComparison.Ordinal)
            : error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        catch (BasicException error)
        {
            throw new InvalidOperationException($"Expected '{message}', received '{error.Message}':\n{source}");
        }
        throw new InvalidOperationException($"Expected an error containing '{message}':\n{source}");
    }
}
