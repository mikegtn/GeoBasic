using GeoBasic.Core;

internal static class SelectCaseTests
{
    internal static void Run()
    {
        const string program = """
            Enum ServiceStatus
                Scheduled
                Delayed
            End Enum

            Class Probe
                Public Calls As Integer
                Public Function Tick(value As Integer) As Integer
                    Me.Calls = Me.Calls + 1
                    Return value
                End Function
            End Class

            Function Select(value As Integer) As Integer
                Return value + 1
            End Function

            Function Describe(status As ServiceStatus) As String
                Select Case status
                    Case ServiceStatus.Scheduled
                        Return "on time"
                    Case Else
                        Return "delayed"
                End Select
            End Function

            Dim probe = New Probe()
            Dim name = "outside"
            Select Case probe.Tick(Select(1))
                Case probe.Tick(1), probe.Tick(2), probe.Tick(3)
                    Dim name = "first"
                    Print name
                    Select Case name
                        Case "first"
                            Print "nested"
                    End Select
                Case probe.Tick(2)
                    Dim name = "second"
                    Print name
                Case Else
                    Print "wrong default"
            End Select
            Print probe.Calls
            Print name
            Print Describe(ServiceStatus.Delayed)
            Select Case 9
                Case 8
                    Print "unexpected"
            End Select
            Select Case "a"
                Case "A"
                    Print "wrong case"
                Case Else
                    Print "ordinal"
            End Select
            """;
        CheckProgram(program, "first\nnested\n3\noutside\ndelayed\nordinal");

        string clauses = string.Join('\n', Enumerable.Range(0, 160).Select(index => $"    Case {index}\n        Return {index}"));
        string alternatives = string.Join(", ", Enumerable.Range(0, 160));
        string flatProgram = $$"""
            Function Choose(value As Integer) As Integer
                Select Case value
            {{clauses}}
                    Case Else
                        Return -1
                End Select
            End Function

            Print Choose(159)
            Print Choose(160)
            Select Case 159
                Case {{alternatives}}
                    Print "wide match"
            End Select
            """;
        CheckProgram(flatProgram, "159\n-1\nwide match");

        Reject("Select Case 1\nEnd Select");
        Reject("Select Case 1\nCase Else\nPrint 1\nCase 2\nPrint 2\nEnd Select");
        Reject("Select Case 1\nCase \"x\"\nPrint 1\nEnd Select");
        Reject("Select Case 1\nCase 1\nPrint 1");
    }

    private static void CheckProgram(string program, string expected)
    {
        using var sourceOutput = new StringWriter();
        BasicEngine.Run(program, sourceOutput);
        CheckOutput(sourceOutput, expected);

        var directory = Directory.CreateTempSubdirectory("geobasic-select-case-");
        try
        {
            string source = Path.Combine(directory.FullName, "select.bas");
            string artifact = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, program);
            BasicEngine.CompileFile(source, artifact);
            using var compiledOutput = new StringWriter();
            BasicEngine.RunFile(artifact, compiledOutput);
            CheckOutput(compiledOutput, expected);
        }
        finally { directory.Delete(true); }

    }

    private static void CheckOutput(StringWriter output, string expected)
    {
        string actual = output.ToString().ReplaceLineEndings("\n").TrimEnd();
        if (actual != expected)
            throw new InvalidOperationException("Unexpected Select Case output:\n" + actual);
    }

    private static void Reject(string source)
    {
        try { BasicEngine.Run(source, TextWriter.Null); }
        catch (BasicException) { return; }
        throw new InvalidOperationException("Expected Select Case to reject:\n" + source);
    }
}
