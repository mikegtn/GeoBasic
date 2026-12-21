using BasicLang.Core;

internal static class DebuggingTests
{
    public static void StatementParity()
    {
        const string source = """
            Class Box
                Public Property Link As Box
                Private stored As Integer
                Public Property Value As Integer
                    Get
                        Return Me.stored
                    End Get
                    Set
                        Me.stored = Value * 2
                    End Set
                End Property
            End Class
            Dim box As Box = New Box()
            box.Link = box
            box.Value = 4
            Dim items = New String[2]
            items[1] = "last"
            Dim x As Integer = 0
            For i As Integer = 0 To 1
                While x < i + 2
                    Dim current = box.Value
                    x = x + 1
                End While
                If True Then
                    Dim X As String = "shadow"
                    Print X
                End If
            Next i
            Print x
            """;

        WithDebugPrograms(source, (interpreted, compiled) =>
        {
            Require(interpreted.Locations.SequenceEqual(compiled.Locations), "Breakable statement locations differ.");
            var treeTrace = new Trace();
            var bytecodeTrace = new Trace();
            using var treeOutput = new StringWriter();
            using var bytecodeOutput = new StringWriter();
            interpreted.Run(treeOutput, null, treeTrace);
            compiled.Run(bytecodeOutput, null, bytecodeTrace);
            Require(treeTrace.Entries.SequenceEqual(bytecodeTrace.Entries), "Debugger traces differ.");
            Require(treeOutput.ToString() == bytecodeOutput.ToString(), "Program output differs.");
            Require(treeOutput.ToString().Replace("\r\n", "\n") == "shadow\nshadow\n3\n", "Unexpected program output.");

            int forLine = FindLine("For i As Integer = 0 To 1");
            var loopTests = treeTrace.Entries.Where(entry => entry.Location.Line == forLine).ToArray();
            Require(loopTests.Length == 3 && loopTests[1].Variables.Contains("i:Integer=1") &&
                loopTests[2].Variables.Contains("i:Integer=2"), "Loop-counter scope or repeated header stop is incorrect.");
            int whileLine = FindLine("While x < i + 2");
            var whileTests = treeTrace.Entries.Where(entry => entry.Location.Line == whileLine).ToArray();
            Require(whileTests.Length == 5 && whileTests.All(entry => !entry.Variables.Contains("current:")),
                "While header stops or lexical scope are incorrect.");
            int printShadowLine = FindLine("Print X");
            var shadowed = treeTrace.Entries.Where(entry => entry.Location.Line == printShadowLine).ToArray();
            Require(shadowed.Length == 2 && shadowed.All(entry => entry.Variables.Contains("X:String=shadow") &&
                !entry.Variables.Contains("x:Integer=")),
                "The nearest variable did not shadow its outer declaration.");
            var final = treeTrace.Entries[^1];
            Require(final.Location.Line == FindLine("Print x") && final.Variables.Contains("x:Integer=3") &&
                !final.Variables.Contains("i:Integer=") && !final.Variables.Contains("X:String="),
                "Loop or branch variables survived after exit.");

            var setter = treeTrace.Entries.Single(entry => entry.Name == "Box.Value.Set");
            Require(setter.Depth == 2 && setter.Location.Line == FindLine("Me.stored = Value * 2") &&
                setter.Caller?.Line == FindLine("box.Value = 4") && setter.Variables.Contains("Value:Integer=4"),
                "Setter frame or caller location is incorrect.");
            var getters = treeTrace.Entries.Where(entry => entry.Name == "Box.Value.Get").ToArray();
            Require(getters.Length == 3 && getters.All(entry => entry.Depth == 2 &&
                entry.Caller?.Line == FindLine("Dim current = box.Value")), "Getter frame or caller location is incorrect.");

            int FindLine(string line) => Array.FindIndex(source.Split('\n'), text => text.Trim() == line) + 1;
        });
    }

    public static void EmptyLoopCancellation()
    {
        WithDebugPrograms("While True\nEnd While", (interpreted, compiled) =>
        {
            foreach (var program in new[] { interpreted, compiled })
            {
                var trace = new Trace(stopAfter: 5);
                try
                {
                    Task.Run(() => program.Run(TextWriter.Null, null, trace))
                        .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    throw new InvalidOperationException("Expected the debugger to interrupt the loop.");
                }
                catch (OperationCanceledException)
                {
                    Require(trace.Entries.Count == 5 && trace.Entries.All(entry => entry.Location.Line == 1),
                        "An empty loop failed to notify the debugger at its header.");
                }
            }
        });
    }

    private sealed record Entry(SourceSpan Location, int Depth, string Name, SourceSpan? Caller, string Variables);

    private sealed class Trace(int stopAfter = int.MaxValue) : IBasicDebugger
    {
        public List<Entry> Entries { get; } = [];

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            var frames = getFrames();
            Require(frames.Count == depth && frames[0].Location == location, "Frame location or depth differs from stop.");
            var variables = frames[0].Variables;
            if (variables.FirstOrDefault(variable => variable.Name == "box") is { } box)
            {
                var fields = box.ReadChildren!(0, 0);
                Require(fields.Count == 2 && fields.All(field => field.Name != "Value"), "Object inspection evaluated a computed property.");
                var link = fields.Single(field => field.Name == "Link");
                if (link.ChildCount > 0)
                    Require(link.ReadChildren!(0, 1).Count == 1, "A cyclic object cannot be inspected lazily.");
            }
            if (variables.FirstOrDefault(variable => variable.Name == "items") is { } items)
            {
                Require(items.Indexed && items.ChildCount == 2, "An array has missing child metadata.");
                var page = items.ReadChildren!(1, 1);
                Require(page.Count == 1 && page[0].Name == "[1]" && page[0].Type == "String", "Incorrect array child page.");
            }
            Entries.Add(new Entry(location, depth, frames[0].Name, depth > 1 ? frames[1].Location : null,
                string.Join(",", variables.Select(variable => $"{variable.Name}:{variable.Type}={variable.Value}"))));
            if (Entries.Count >= stopAfter)
                throw new OperationCanceledException();
        }
    }

    private static void WithDebugPrograms(string source, Action<BasicDebugProgram, BasicDebugProgram> action)
    {
        var directory = Directory.CreateTempSubdirectory("basiclang-debug-");
        try
        {
            string sourcePath = Path.Combine(directory.FullName, "main.bas");
            string compiledPath = Path.ChangeExtension(sourcePath, ".blc");
            File.WriteAllText(sourcePath, source);
            BasicEngine.CompileFile(sourcePath, compiledPath);
            action(BasicEngine.PrepareDebugFile(sourcePath), BasicEngine.PrepareDebugFile(compiledPath));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
