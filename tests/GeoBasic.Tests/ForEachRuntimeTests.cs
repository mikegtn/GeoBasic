using GeoBasic.Core;

internal static class ForEachRuntimeTests
{
    public static void ExecutionParity()
    {
        const string source = """
            Type Row
                Amount As Integer
            End Type

            Class Source
                Public Property Calls As Integer
                Public Function Values() As Integer[]
                    Me.Calls = Me.Calls + 1
                    Return New Integer[2]
                End Function
            End Class

            Function FirstValue(items As List(Of Integer)) As Integer
                Try
                    For Each item In items
                        Return item
                    Next item
                Finally
                    Print "cleanup"
                End Try
                Return -1
            End Function

            Dim data = New Integer[3]
            data[0] = 1
            data[1] = 2
            data[2] = 3
            Dim item = 99
            For Each item As Double In data
                Print item
                data[1] = 20
                item = -10
            Next item
            Print item
            Print data[1]

            Dim provider = New Source()
            For Each unused In provider.Values()
                Print provider.Calls
            Next unused
            Print provider.Calls

            Dim visited = 0
            For i As Integer = 0 To 1
                For Each outer In data
                    For Each inner In data
                        visited = visited + 1
                    Next inner
                Next outer
            Next i
            Print visited

            Dim numbers = New List(Of Integer)()
            numbers.Add(4)
            numbers.Add(5)
            For Each number In numbers
                Print number
                numbers.Clear()
                numbers.Add(40)
            Next
            Print numbers.Count
            Print FirstValue(numbers)

            Try
                For Each number In numbers
                    Throw "exit"
                Next number
            Catch
                Print "caught"
            End Try
            For Each number In numbers
                Print number
            Next number

            Dim table = New Dictionary(Of String,Row)()
            Dim record As Row
            record.Amount = 7
            table.Add("first", record)
            record.Amount = 8
            table.Add("second", record)
            For Each entry As KeyValuePair(Of String,Row) In table
                Print entry.Key
                Print entry.Value.Amount
                table["second"].Amount = 50
                Dim valueCopy = entry.Value
                valueCopy.Amount = -1
                Print entry.Value.Amount
            Next entry
            Print table["second"].Amount

            Dim empty = New Integer[0]
            For Each value In empty
                Print "unexpected"
            Next value
            Dim missing As Integer[]
            Try
                For Each value In missing
                    Print "unexpected"
                Next
            Catch
                Print "missing"
            End Try
            """;
        const string expected = """
            1
            2
            3
            99
            20
            1
            1
            1
            18
            4
            5
            1
            cleanup
            40
            caught
            40
            first
            7
            7
            second
            8
            8
            50
            missing
            """;

        WithFiles(source, (interpreted, compiled) =>
        {
            foreach (var path in new[] { interpreted, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                var actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
                Require(actual == expected.ReplaceLineEndings("\n"), "Unexpected For Each output: " + output);
            }
        });
    }

    public static void DebuggerIterations()
    {
        const string source = """
            Dim numbers = New List(Of Integer)()
            numbers.Add(10)
            numbers.Add(20)
            For Each item In numbers
                Print item
            Next
            Print numbers.Count
            Dim table = New Dictionary(Of String,Integer)()
            table.Add("key", 30)
            For Each entry In table
                Print entry.Value
            Next entry
            Print table.Count
            """;

        WithFiles(source, (interpreted, compiled) =>
        {
            foreach (var path in new[] { interpreted, compiled })
            {
                var observer = new IterationObserver();
                BasicEngine.PrepareDebugFile(path).Run(TextWriter.Null, null, observer);
                Require(observer.HeaderValues.SequenceEqual(new[] { "absent", "20", "20" }),
                    "Unexpected loop header debugger state: " + string.Join(", ", observer.HeaderValues));
                Require(observer.BodyValues.SequenceEqual(new[] { "10", "20" }), "Loop iterator is not updated.");
                Require(observer.PairInspected, "Dictionary iterator pair was not inspected.");
            }
        });
    }

    private sealed class IterationObserver : IBasicDebugger
    {
        public List<string> HeaderValues { get; } = [];
        public List<string> BodyValues { get; } = [];
        public bool PairInspected { get; private set; }

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            var locals = getFrames()[0].Variables;
            if (location.Line == 4)
                HeaderValues.Add(locals.SingleOrDefault(v => v.Name == "item")?.Value ?? "absent");
            if (location.Line == 5)
            {
                var item = locals.Single(v => v.Name == "item");
                Require(item.Type == "Integer", "Incorrect inferred loop variable type.");
                BodyValues.Add(item.Value);
            }
            if (location.Line == 7)
                Require(!locals.Any(v => v.Name == "item"), "Loop variable leaked into surrounding scope.");
            if (location.Line == 11)
            {
                var pair = locals.Single(v => v.Name == "entry");
                Require(pair.Type == "KeyValuePair(Of String,Integer)" && pair.ChildCount == 2,
                    "Incorrect dictionary iteration type.");
                var members = pair.ReadChildren!(0, 0);
                Require(members.Single(v => v.Name == "Key").Value == "key", "Missing dictionary key.");
                Require(members.Single(v => v.Name == "Value").Value == "30", "Missing dictionary value.");
                PairInspected = true;
            }
            if (location.Line == 13)
                Require(!locals.Any(v => v.Name == "entry"), "Dictionary iterator leaked into surrounding scope.");
        }
    }

    private static void WithFiles(string source, Action<string, string> action)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-foreach-");
        try
        {
            string interpreted = Path.Combine(directory.FullName, "main.bas");
            string compiled = Path.ChangeExtension(interpreted, ".blc");
            File.WriteAllText(interpreted, source);
            BasicEngine.CompileFile(interpreted, compiled);
            action(interpreted, compiled);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
