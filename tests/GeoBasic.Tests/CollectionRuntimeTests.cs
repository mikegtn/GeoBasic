using GeoBasic.Core;

internal static class CollectionRuntimeTests
{
    public static void ExecutionParity()
    {
        const string source = """
            Type Entry
                Amount As Integer
            End Type

            Function Fail() As Integer
                Throw "failed"
            End Function

            Dim row As Entry
            row.Amount = 4
            Dim rows = New List(Of Entry)()
            rows.Add(row)
            row.Amount = 7
            Print rows[0].Amount
            rows[0].Amount = 9
            Dim snapshot = rows.ToArray()
            rows[0].Amount = 12
            Print snapshot[0].Amount
            Print rows[0].Amount

            Dim numbers = New List(Of Double)()
            numbers.Add(2)
            numbers.Append(4)
            numbers.Insert(1, 3)
            Print numbers.IndexOf(3)
            Print numbers.Contains(2)
            Print numbers.Remove(2)
            numbers.RemoveAt(1)
            Print numbers.Count
            numbers.Clear()
            Print numbers.Length

            Dim amounts = New Dictionary(Of String,Integer)()
            amounts.Add("a", 1)
            amounts["b"] = 2
            amounts["a"] = 7
            Print amounts["a"]
            Try
                amounts.Add("a", 10)
            Catch
                Print "duplicate"
            End Try
            Try
                Print amounts["missing"]
            Catch
                Print "missing"
            End Try
            Try
                amounts["failed"] = Fail()
            Catch
                Print amounts.ContainsKey("failed")
            End Try
            Print amounts.Remove("a")
            amounts["c"] = 3
            amounts["a"] = 5
            Dim keys = amounts.Keys()
            Dim values = amounts.Values()
            For i As Integer = 0 To keys.Length - 1
                Print keys[i]
                Print values[i]
            Next i
            amounts.Clear()
            Print amounts.Count

            Dim indexed = New Dictionary(Of Double,String)()
            indexed.Add(1, "one")
            Print indexed[1.0]
            Print indexed.ContainsKey(1)

            Dim records = New Dictionary(Of String,Entry)()
            records["row"] = row
            row.Amount = 20
            Print records["row"].Amount
            records["row"].Amount = 25
            Dim recordCopy = records.Values()
            records["row"].Amount = 30
            Print recordCopy[0].Amount

            Dim none As Integer[]
            Dim empty = New Integer[0]
            Dim real = New Integer[3]
            Dim count = ArrayLen(none)
            Print count
            Print none.Len
            Print count = Nothing
            count = empty.ArrayLen()
            Print count
            Print empty.Len
            Print real.Len
            Print ToInt(real.Len)
            """;
        const string expected = """
            4
            9
            12
            1
            True
            True
            1
            0
            7
            duplicate
            missing
            False
            True
            b
            2
            c
            3
            a
            5
            0
            one
            True
            7
            25
            Nothing
            Nothing
            True
            0
            0
            3
            3
            """;
        WithFiles(source, (sourcePath, compiledPath) =>
        {
            using var interpreted = new StringWriter();
            using var compiled = new StringWriter();
            BasicEngine.RunFile(sourcePath, interpreted);
            BasicEngine.RunFile(compiledPath, compiled);
            Require(Normalize(interpreted.ToString()) == Normalize(expected), "Unexpected native collection output: " + interpreted);
            Require(Normalize(compiled.ToString()) == Normalize(expected), "Unexpected bytecode collection output: " + compiled);
        });
    }

    public static void DebuggerCollections()
    {
        const string source = """
            Dim values = New List(Of Integer)()
            values.Add(10)
            values.Add(20)
            Dim table = New Dictionary(Of String,List(Of Integer))()
            table.Add("items", values)
            Dim missing As Integer[]
            Dim length = missing.Len
            Print values.Count
            """;
        WithFiles(source, (sourcePath, compiledPath) =>
        {
            foreach (string path in new[] { sourcePath, compiledPath })
            {
                var observer = new CollectionObserver();
                BasicEngine.PrepareDebugFile(path).Run(TextWriter.Null, null, observer);
                Require(observer.Inspected, "Collection debugger did not inspect final statement.");
            }
        });
    }

    private sealed class CollectionObserver : IBasicDebugger
    {
        public bool Inspected { get; private set; }
        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            if (location.Line != 8) return;
            var locals = getFrames()[0].Variables;
            var values = locals.Single(v => v.Name == "values");
            Require(values.Type == "List(Of Integer)" && values.ChildCount == 2 && values.Indexed,
                "List debugger metadata is incorrect.");
            var item = values.ReadChildren!(1, 1).Single();
            Require(item.Name == "[1]" && item.Value == "20", "List debugger paging is incorrect.");
            var table = locals.Single(v => v.Name == "table");
            Require(table.ChildCount == 1 && table.Indexed, "Dictionary debugger metadata is incorrect.");
            var entry = table.ReadChildren!(0, 1).Single();
            var fields = entry.ReadChildren!(0, 0);
            Require(fields.Single(v => v.Name == "Key").Value == "items", "Dictionary key is missing.");
            Require(fields.Single(v => v.Name == "Value").ReadChildren!(1, 1).Single().Value == "20",
                "Nested dictionary value is missing.");
            var length = locals.Single(v => v.Name == "length");
            Require(length.Type == "Integer?" && length.Value == "Nothing", "Inferred nullable debugger type is incorrect.");
            Inspected = true;
        }
    }

    private static void WithFiles(string source, Action<string, string> action)
    {
        var dir = Directory.CreateTempSubdirectory("geobasic-collections-");
        try
        {
            string sourcePath = Path.Combine(dir.FullName, "main.bas");
            string compiledPath = Path.Combine(dir.FullName, "main.blc");
            File.WriteAllText(sourcePath, source);
            BasicEngine.CompileFile(sourcePath, compiledPath);
            action(sourcePath, compiledPath);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static string Normalize(string output) => output.Replace("\r\n", "\n").TrimEnd('\n');

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
