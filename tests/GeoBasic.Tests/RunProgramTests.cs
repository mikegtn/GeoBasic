using System.Diagnostics;
using GeoBasic.Core;

/// <summary>RunProgram and its ProgramResult, added in 0.48. This test runner is the program that the tests run.</summary>
internal static class RunProgramTests
{
    internal static readonly (string Name, Action Run)[] Groups =
    [
        (nameof(ResultsAndArguments), ResultsAndArguments),
        (nameof(FindingPrograms), FindingPrograms),
        (nameof(TimeLimits), TimeLimits),
        (nameof(ExitedProgramWithOpenPipes), ExitedProgramWithOpenPipes),
        (nameof(LargeOutput), LargeOutput),
        (nameof(BackgroundPrograms), BackgroundPrograms),
        (nameof(ChildEnvironment), ChildEnvironment),
        (nameof(EnvironmentLifetime), EnvironmentLifetime),
        (nameof(ResultType), ResultType),
        (nameof(ProgramsOnly), ProgramsOnly),
        (nameof(WindowsPrograms), WindowsPrograms)
    ];

    internal static void Run()
    {
        foreach (var (_, run) in Groups)
            run();
    }

    /// <summary>Acts as the program that a test runs.</summary>
    internal static int Child(string[] arguments)
    {
        switch (arguments[0])
        {
            case "show":
                Console.OutputEncoding = new System.Text.UTF8Encoding(false);
                foreach (string argument in arguments.Skip(1))
                    Console.Write($"[{argument}]");
                return 0;
            case "fail":
                Console.Out.Write("half done");
                Console.Error.Write("no more paper");
                return 3;
            case "read":
                Console.Write($"[{Console.In.ReadToEnd()}]");
                return 0;
            case "environment":
                Console.Write(Environment.GetEnvironmentVariable(arguments[1]) is { } value ? $"[{value}]" : "missing");
                return 0;
            case "folder":
                Console.Write(Path.GetFileName(Directory.GetCurrentDirectory()));
                return 0;
            case "fill":
                // Fill both pipes in turn. Reading one to its end before the other would never finish.
                string block = new('x', 100_000);
                for (long count = long.Parse(arguments[1]); count > 0; count--)
                {
                    Console.Out.Write(block);
                    Console.Error.Write(block);
                }
                return 0;
            case "slow":
                Thread.Sleep(TimeSpan.FromSeconds(2));
                File.WriteAllText(arguments[1], "finished");
                return 0;
            case "parent":
                using (var child = Process.Start(ChildStart("slow", arguments[1])))
                    child!.WaitForExit();
                return 0;
            case "exit-before-child":
                using (Process.Start(ChildStart("hold-output-open")))
                    return 0;
            case "hold-output-open":
                Thread.Sleep(TimeSpan.FromSeconds(3));
                return 0;
            default:
                return 99;
        }
    }

    private static ProcessStartInfo ChildStart(params string[] arguments)
    {
        var start = new ProcessStartInfo(Program);
        foreach (string argument in Prefix.Concat(arguments))
            start.ArgumentList.Add(argument);
        return start;
    }

    private static string Program => Environment.ProcessPath!;

    // dotnet runs the test assembly unless the tests have their own launcher.
    private static string[] Prefix => Path.GetFileNameWithoutExtension(Program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
        ? [typeof(RunProgramTests).Assembly.Location, "--child-program"] : ["--child-program"];

    // Gives a test the String[] variable "child", the arguments that make this runner act as the child program.
    private static string WithChild(string source, params string[] arguments)
    {
        string[] all = [.. Prefix, .. arguments];
        var setup = new System.Text.StringBuilder($"Dim runner = {Quote(Program)}\nDim child = New String[{all.Length}]\n");
        for (int index = 0; index < all.Length; index++)
            setup.Append($"child[{index}] = {Quote(all[index])}\n");
        return setup + source;
    }

    private static string Quote(string text) => '"' + text.Replace("\"", "\"\"") + '"';

    internal static void ResultsAndArguments()
    {
        // Each argument arrives as it is. No shell reads it, so none of these characters has a special meaning.
        string[] awkward = ["Bath Spa", "", "a\"b", "\"quoted\"", @"C:\folder\", @"\\\""", "*", "%PATH%", "$HOME", "`id`", "; exit 4", "--flag=é✓🚂", "&|<>^"];
        CheckProgram(WithChild("Print RunProgram(runner, child).Output", ["show", .. awkward]),
            string.Concat(awkward.Select(argument => $"[{argument}]")));

        // A program that reports a failure still gives a result.
        const string report = """
            Dim result = RunProgram(runner, child)
            Print result.ExitCode
            Print result.Output
            Print result.ErrorOutput
            Print result
            """;
        CheckProgram(WithChild(report, "fail"), "3\nhalf done\nno more paper\nProgramResult");

        // The program has nothing to read, so one that asks for input does not wait for it.
        CheckProgram(WithChild("Print runner.RunProgram(child).Output", "read"), "[]");
        CheckProgram(WithChild("Print RunProgram(runner, child, 30).Output = CurrentDirectory().FileName()", "folder"), "True");

        Reject("Print RunProgram()", "'RunProgram' expects 1 or 2 or 3 arguments, but received 0.");
        Reject("Print RunProgram(4)", "'RunProgram' expects String for argument 1, but received Integer.");
        Reject("Print RunProgram(\"git\", \"status\")", "'RunProgram' expects String[] for argument 2, but received String.");
        Reject("Print RunProgram(\"git\", Split(\"status\", \" \"), \"60\")",
            "'RunProgram' expects Duration or Number for argument 3, but received String.");
        Fail(WithChild("child[0] = \"a\" & CharFromCode(0)\nPrint RunProgram(runner, child)", "show"),
            "'RunProgram' cannot pass a null character to a program.");
        Fail("Dim none As String[]\nPrint RunProgram(\"git\", none)", "'RunProgram' expects an array of arguments, but received Nothing.");
        Fail("Transaction\n    Print RunProgram(\"git\")\nEnd Transaction", "RunProgram");
    }

    internal static void FindingPrograms()
    {
        Fail("Print RunProgram(\"no-such-program\")",
            "'RunProgram' cannot find the program 'no-such-program' in the folders of the PATH variable.");
        Fail("Print RunProgram(\"./no-such-program\")", "'RunProgram' cannot find the program './no-such-program'.");
        Fail("Print RunProgram(\"  \")", "'RunProgram' expects the name or path of a program.");

        // A name on its own is never taken from the current directory, where any download could have that name.
        string extension = OperatingSystem.IsWindows() ? ".exe" : "";
        string local = Path.Combine(Directory.GetCurrentDirectory(), "geobasic-local-program" + extension);
        try
        {
            if (OperatingSystem.IsWindows())
                File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), local, true);
            else
            {
                // A copy of a system program is no use here. On some systems they are all one file, which goes by its name.
                File.WriteAllText(local, "#!/bin/sh\nexit 0\n");
                File.SetUnixFileMode(local, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
            CheckProgram("Print RunProgram(\"./geobasic-local-program\").ExitCode", "0");
            Fail("Print RunProgram(\"geobasic-local-program\")", "cannot find the program 'geobasic-local-program'");
        }
        finally { File.Delete(local); }

        CheckProgram($"Print RunProgram(\"{(OperatingSystem.IsWindows() ? "whoami" : "true")}\").ExitCode", "0");
        if (OperatingSystem.IsWindows())
            return;

        string text = Path.Combine(Path.GetTempPath(), $"geobasic-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(text, "not a program");
            Fail($"Print RunProgram({Quote(text)})", $"'RunProgram' cannot run '{text}', because it is not marked as executable.");
            File.SetUnixFileMode(text, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Fail($"Print RunProgram({Quote(text)})", $"'RunProgram' cannot start '{text}': ");
        }
        finally { File.Delete(text); }
    }

    internal static void TimeLimits()
    {
        string finished = Path.Combine(Path.GetTempPath(), $"geobasic-{Guid.NewGuid():N}.txt");
        // The program and any that it started are stopped, so the file never appears.
        foreach (var (mode, limit, words) in new[] { ("slow", "0.5", "0.5 seconds"), ("parent", "Seconds(1)", "1 second") })
        {
            var clock = Stopwatch.StartNew();
            Fail(WithChild($"Print RunProgram(runner, child, {limit})", mode, finished),
                $"'RunProgram' stopped '{Program}', which was still running after {words}. The third argument sets the time limit.");
            if (clock.Elapsed > TimeSpan.FromSeconds(1.9))
                throw new InvalidOperationException($"Stopping a program took {clock.Elapsed}.");
        }
        Thread.Sleep(2500);
        if (File.Exists(finished))
            throw new InvalidOperationException("A program went on after its time limit.");

        foreach (string limit in new[] { "0", "-1", "Seconds(0)", "1e300" })
            Fail(WithChild($"Print RunProgram(runner, child, {limit})", "show"),
                "RunProgram timeout must be a positive finite Duration or number of seconds");
    }

    internal static void ExitedProgramWithOpenPipes()
    {
        Fail(WithChild("Print RunProgram(runner, child, Seconds(1))", "exit-before-child"),
            $"'RunProgram' timed out waiting for output from '{Program}' after 1 second. The third argument sets the time limit.");
    }

    internal static void LargeOutput()
    {
        CheckProgram(WithChild("""
            Dim result = RunProgram(runner, child)
            Print Len(result.Output)
            Print Len(result.ErrorOutput)
            """, "fill", "50"), "5000000\n5000000");
        Fail(WithChild("Print RunProgram(runner, child).ExitCode", "fill", "100000"),
            $"'RunProgram' stopped '{Program}', because it wrote more than 64 MB. Let it write to a file instead.");
    }

    internal static void BackgroundPrograms()
    {
        const string finished = """
            Sub Finished(result As ProgramResult)
                Print result.Output
            End Sub

            """;
        CheckProgram(WithChild(finished + "Async(RunProgram(runner, child) As ProgramResult, Finished)\nPrint \"started\"", "show", "a"), "started\n[a]");
        CheckProgram(WithChild(finished + "Wait(RunProgram(runner, child) As ProgramResult, Finished)", "show", "a"), "[a]");

        // Giving up on the wait stops the program.
        string late = Path.Combine(Path.GetTempPath(), $"geobasic-{Guid.NewGuid():N}.txt");
        Fail(WithChild(finished + "Wait(RunProgram(runner, child) As ProgramResult, Finished, 0.5)", "slow", late), "Wait timed out.");
        Thread.Sleep(2500);
        if (File.Exists(late))
            throw new InvalidOperationException("A program went on after its wait ended.");
    }

    internal static void ChildEnvironment()
    {
        const string variable = "GEOBASIC_PROGRAM_ENVIRONMENT_TEST";
        const string renamedVariable = "geobasic_program_environment_test";
        const string program = """
            Sub Finished(result As ProgramResult)
                Print result.Output
            End Sub

            SetEnvironment("GEOBASIC_PROGRAM_ENVIRONMENT_TEST", "report settings")
            Print Environment("GEOBASIC_PROGRAM_ENVIRONMENT_TEST", "fallback")
            Print Environment("geobasic_program_environment_test", "case-sensitive")
            Wait(RunProgram(runner, child) As ProgramResult, Finished)

            Dim empty As String? = ""
            SetEnvironment("GEOBASIC_PROGRAM_ENVIRONMENT_TEST", empty)
            Async(RunProgram(runner, child) As ProgramResult, Finished)
            """;
        string alternate = OperatingSystem.IsWindows() ? "report settings" : "case-sensitive";
        CheckProgram(WithChild(program, "environment", variable), $"report settings\n{alternate}\n[report settings]\n[]");

        // Mask a host variable, but still resolve a bare executable using the host's search path.
        string executable = OperatingSystem.IsWindows() ? "whoami" : "true";
        CheckProgram(WithChild($"""
            SetEnvironment("PATH", Nothing)
            Print Environment("PATH", "missing")
            Print RunProgram(runner, child).Output
            Print RunProgram("{executable}").ExitCode
            """, "environment", "PATH"), "missing\nmissing\n0");
        if (Environment.GetEnvironmentVariable(variable) is not null || Environment.GetEnvironmentVariable(renamedVariable) is not null)
            throw new InvalidOperationException("A GeoBasic run changed the test host environment.");

        Reject("SetEnvironment(\"name\")", "'SetEnvironment' expects 2 arguments, but received 1.");
        Reject("SetEnvironment(\"name\", 1)", "'SetEnvironment' expects String? for argument 2, but received Integer.");
        Fail("SetEnvironment(\"\", \"value\")", "SetEnvironment requires a variable name");
        Fail("SetEnvironment(\"no=equal\", \"value\")", "SetEnvironment requires a variable name");
        Fail("SetEnvironment(\"name\", \"value\" & CharFromCode(0))", "SetEnvironment requires a value without a null character.");
        Fail("Transaction\n    SetEnvironment(\"name\", \"value\")\nEnd Transaction", "SetEnvironment");
        InModule("Sub Configure()\n    SetEnvironment(\"name\", \"value\")\nEnd Sub", "Tools.Configure()", null,
            "Only a program can use SetEnvironment, but 'Tools' is a module. Set it in the program before calling the module.");
    }

    internal static void EnvironmentLifetime()
    {
        var command = new BasicCommand();
        const string value = "Environment(\"GEOBASIC_ENVIRONMENT_LIFETIME_TEST\", \"absent\")";
        const string set = "SetEnvironment(\"GEOBASIC_ENVIRONMENT_LIFETIME_TEST\", \"session\")";
        BasicEngine.Run(set, TextWriter.Null, null, command);
        using var subsequent = new StringWriter();
        BasicEngine.Run("Print " + value, subsequent, null, command);
        CheckOutput(subsequent, "absent");

        using var output = new StringWriter();
        using var session = new BasicSession(output);
        session.Submit(set);
        session.Submit("Print " + value);
        session.Reset();
        session.Submit("Print " + value);
        CheckOutput(output, "session\nabsent");
    }

    internal static void ResultType()
    {
        CheckProgram(WithChild("""
            Function First(results As List(Of ProgramResult)) As ProgramResult
                Return results[0]
            End Function
            Dim none As ProgramResult
            Print none = Nothing
            Dim results = New List(Of ProgramResult)()
            results.Add(RunProgram(runner, child))
            Print First(results).ExitCode + 1
            """, "fail"), "True\n4");
        const string result = "Dim result As ProgramResult\n";
        Reject(result + "result.Output = \"x\"", "ProgramResult property 'Output' is read-only.");
        Reject(result + "Print result.Text", "ProgramResult has no property named 'Text'.");
        Reject("Print New ProgramResult()", "ProgramResult cannot be constructed directly; it is returned by RunProgram.");
        Reject("Print JsonSerialize(RunProgram(\"git\"))", "ProgramResult");
    }

    internal static void ProgramsOnly()
    {
        const string message = "Only a program can use RunProgram, but 'Tools' is a module. Call it in the program and pass the result to the module.";
        foreach (string body in new[]
        {
            "Function Version() As String\n    Return RunProgram(\"git\").Output\nEnd Function",
            "Function Version() As String\n    Return \"git\".RunProgram(Split(\"a\", \" \")).Output\nEnd Function",
            "Class Git\n    Public Function Version() As String\n        Return \"git\".RunProgram().Output\n    End Function\nEnd Class",
            "Sub Finished(result As ProgramResult)\nEnd Sub\nSub Start()\n    Async(RunProgram(\"git\") As ProgramResult, Finished)\nEnd Sub"
        })
            InModule(body, "Print 1", null, message);
        // The code of a generic class is checked with the types that a program gives it.
        InModule("Class Git(Of T)\n    Public Function Version() As String\n        Return RunProgram(\"git\").Output\n    End Function\nEnd Class",
            "Print New Tools.Git(Of String)().Version()", null, message, checkedAlone: false);

        // A module can read a result, and a routine of its own can have the name.
        InModule("Function Report(result As ProgramResult) As String\n    Return result.Output\nEnd Function",
            WithChild("Print Tools.Report(RunProgram(runner, child))", "show", "a"), "[a]", null);
        InModule("Function RunProgram(name As String) As String\n    Return \"own \" & name\nEnd Function\nFunction Go() As String\n    Return RunProgram(\"a\")\nEnd Function",
            "Print Tools.Go()", "own a", null);
        CheckProgram("Function RunProgram(name As String) As String\n    Return \"own \" & name\nEnd Function\nPrint RunProgram(\"a\")", "own a");
    }

    internal static void WindowsPrograms()
    {
        if (!OperatingSystem.IsWindows())
            return;
        // Programs that ignore UTF-8 write in the code page of the console or of Windows.
        // Echo shows its text as cmd receives it, with quotation marks if there is a space, so this has none.
        CheckProgram("Print RunProgram(\"cmd\", Split(\"/c echo £5-café\", \" \")).Output.Trim()", "£5-café");

        string batch = Path.Combine(Path.GetTempPath(), $"geobasic-{Guid.NewGuid():N}.cmd");
        try
        {
            File.WriteAllText(batch, "@echo ran");
            foreach (string name in new[] { batch, batch + ".", batch + " ", batch[..^4] })
                Fail($"Print RunProgram({Quote(name)})", "'RunProgram' does not run batch files, because Windows can read their arguments as commands.");
            CheckProgram($"Print RunProgram(\"cmd\", Split(\"/c|{batch}\", \"|\")).Output.Trim()", "ran");
        }
        finally { File.Delete(batch); }
    }

    private static void InModule(string body, string program, string? expected, string? message, bool checkedAlone = true)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-program-");
        try
        {
            string module = Path.Combine(directory.FullName, "Tools.bas");
            string source = Path.Combine(directory.FullName, "main.bas");
            File.WriteAllText(module, $"Module Tools\n{body}\nEnd Module\n");
            File.WriteAllText(source, "Import Tools\n" + program);
            if (message is not null)
            {
                ExpectError(() => BasicEngine.RunFile(source, TextWriter.Null), message, body);
                if (checkedAlone)
                    ExpectError(() => BasicEngine.CompileFile(module, Path.ChangeExtension(module, ".blc")), message, body);
                return;
            }
            using var output = new StringWriter();
            BasicEngine.RunFile(source, output);
            CheckOutput(output, expected!);
        }
        finally { directory.Delete(true); }
    }

    private static void CheckProgram(string program, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-program-");
        try
        {
            string source = Path.Combine(directory.FullName, "main.bas");
            string artifact = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, program);
            BasicEngine.CompileFile(source, artifact);
            foreach (string path in new[] { source, artifact })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                CheckOutput(output, expected);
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

    private static void Fail(string program, string message) =>
        ExpectError(() => BasicEngine.Run(program, TextWriter.Null), message, program);

    private static void Reject(string program, string message) => ExpectError(() => BasicEngine.Check(program), message, program);

    private static void ExpectError(Action action, string message, string program)
    {
        try { action(); }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
        catch (BasicException error)
        {
            throw new InvalidOperationException($"Expected '{message}', received '{error.Message}':\n{program}");
        }
        throw new InvalidOperationException($"Expected an error containing '{message}':\n{program}");
    }
}
