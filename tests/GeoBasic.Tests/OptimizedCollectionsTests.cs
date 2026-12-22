using GeoBasic.Core;
using System.Runtime.CompilerServices;

internal static class OptimizedCollectionsTests
{
    public static void NativeEngagement()
    {
        if (!RuntimeFeature.IsDynamicCodeSupported || !RuntimeFeature.IsDynamicCodeCompiled)
            return;

        var syntax = Parser.Parse("""
            Function Total() As Integer
                Dim values = New List(Of Integer)()
                Dim table = New Dictionary(Of Integer, Integer)()
                For i As Integer = 0 To 5
                    values.Add(i * 2)
                    table.Add(i, values[i])
                Next i
                For i As Integer = 0 To values.Count - 1
                    values[i] = values[i] + 1
                    table[i] = table[i] + values[i]
                Next i
                Return values[5] + table[5] + table.Count
            End Function
            """);
        TypeChecker.Check(syntax);
        var block = NativeBlock.TryCompileRoutine(syntax.Routines.Single(), _ => null) ??
            throw new InvalidOperationException("Expected a native routine for typed list and dictionary operations.");
        var context = new NativeBlockContext([], [], block.Locations);
        Require(block.TryInvoke(context, out var result) && context.Entered && result.IntegerValue == 38,
            "Native typed collection operations returned an incorrect result.");

        VerifyFaults(requireNative: true);
    }

    public static void AddressAndOrdering()
    {
        const string source = """
            Function Shift(values As List(Of Integer)) As Integer
                values.RemoveAt(0)
                values.Insert(0, 80)
                Return 91
            End Function
            Function Fail() As Integer
                Throw "failed"
            End Function
            Function DeleteKey(table As Dictionary(Of Integer, Integer)) As Integer
                table.Remove(1)
                table.Add(3, 30)
                Return 12
            End Function
            Dim values = New List(Of Integer)()
            values.Add(4)
            values.Add(5)
            values[0] = Shift(values)
            Print values[0]
            Print values[1]
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(1, 10)
            table.Add(2, 20)
            table[1] = DeleteKey(table)
            Print table[1]
            Dim keys = table.Keys()
            Dim contents = table.Values()
            For i As Integer = 0 To keys.Length - 1
                Print keys[i]
                Print contents[i]
            Next i
            Try
                table[4] = Fail()
            Catch
                Print table.ContainsKey(4)
            End Try
            Dim typed = New List(Of Double)()
            typed.Add(2)
            typed[0] = 4
            Print typed[0] / 2
            Dim doubles = New Dictionary(Of Double, Double)()
            doubles.Add(1, 2)
            doubles[1.0] = 7
            Print doubles[1]
            """;
        const string expected = "80\n5\n12\n2\n20\n3\n30\n1\n12\nFalse\n2\n7";
        var directory = Directory.CreateTempSubdirectory("geobasic-optimized-collections-");
        try
        {
            var sourcePath = Path.Combine(directory.FullName, "main.bas");
            var compiledPath = Path.Combine(directory.FullName, "main.blc");
            File.WriteAllText(sourcePath, source);
            BasicEngine.CompileFile(sourcePath, compiledPath);
            foreach (var path in new[] { sourcePath, compiledPath })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                Require(output.ToString().Replace("\r\n", "\n").TrimEnd('\n') == expected,
                    "Unexpected typed collection output: " + output);
            }
        }
        finally { directory.Delete(recursive: true); }

        VerifyFaults(requireNative: false);
    }

    private static void VerifyFaults(bool requireNative)
    {
        const string source = """
            Function Bounds(items As List(Of Integer)) As Integer
                items.Add(7)
                items[9] = 1 \ 0
                Return 1
            End Function
            Function Duplicate(table As Dictionary(Of Integer,Integer)) As Integer
                table[8] = 80
                table.Add(1, 5)
                Return 1
            End Function
            Function Absent(items As List(Of Integer)) As Integer
                Return items[1 \ 0]
            End Function

            Dim items = New List(Of Integer)()
            Try
                Print Bounds(items)
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
            End Try
            Print items[0]
            Dim table = New Dictionary(Of Integer,Integer)()
            table.Add(1, 11)
            Try
                Print Duplicate(table)
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
            End Try
            Print table[8]
            Print table[1]
            Dim missing As List(Of Integer)
            Try
                Print Absent(missing)
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
            End Try
            """;
        var syntax = Parser.Parse(source);
        TypeChecker.Check(syntax);
        var bounds = syntax.Routines[0];
        var duplicate = syntax.Routines[1];
        var absent = syntax.Routines[2];
        var boundsSpan = ((AssignStmt)bounds.Body[1]).Target.Span;
        var duplicateSpan = ((ExprStmt)duplicate.Body[1]).Expression.Span;
        var absentSpan = ((IndexExpr)((ReturnStmt)absent.Body[0]).Value!).Receiver.Span;
        const string boundsMessage = "List index 9 is out of bounds for count 1.";
        const string duplicateMessage = "Dictionary already contains this key.";
        const string absentMessage = "Cannot index Nothing.";

        if (requireNative)
        {
            var list = new BasicList("Integer");
            var dictionary = new BasicDictionary("Integer", "Integer");
            dictionary.Invoke("Add", [1L, 11L], default);
            VerifyNativeFault(bounds, list, boundsMessage, boundsSpan);
            Require(list.Count == 1 && Equals(list.ElementAt(0, default).Value, 7L),
                "Native list fault lost an earlier append.");
            VerifyNativeFault(duplicate, dictionary, duplicateMessage, duplicateSpan);
            Require(dictionary.Count == 2 && Equals(dictionary.ElementAt(8L, default).Value, 80L) &&
                Equals(dictionary.ElementAt(1L, default).Value, 11L),
                "Native duplicate-key fault lost earlier assignments or changed the existing key.");
            VerifyNativeFault(absent, null, absentMessage, absentSpan);
            return;
        }

        var expected = string.Join('\n', new[]
        {
            boundsMessage, boundsSpan.Line.ToString(), boundsSpan.Column.ToString(), "7",
            duplicateMessage, duplicateSpan.Line.ToString(), duplicateSpan.Column.ToString(), "80", "11",
            absentMessage, absentSpan.Line.ToString(), absentSpan.Column.ToString()
        });
        var directory = Directory.CreateTempSubdirectory("geobasic-collection-faults-");
        try
        {
            var sourcePath = Path.Combine(directory.FullName, "faults.bas");
            var compiledPath = Path.Combine(directory.FullName, "faults.blc");
            File.WriteAllText(sourcePath, source);
            BasicEngine.CompileFile(sourcePath, compiledPath);
            foreach (var path in new[] { sourcePath, compiledPath })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                Require(output.ToString().ReplaceLineEndings("\n").TrimEnd('\n') == expected,
                    "Incorrect collection fault behaviour or diagnostic: " + output);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void VerifyNativeFault(RoutineDecl routine, object? argument, string message, SourceSpan span)
    {
        var block = NativeBlock.TryCompileRoutine(routine, _ => null) ??
            throw new InvalidOperationException($"Expected native typed collection support for {routine.Name}.");
        var parameter = new Cell(routine.Parameters.Single().TypeName, argument);
        var context = new NativeBlockContext([parameter], [], block.Locations);
        try
        {
            block.TryInvoke(context, out _);
            throw new InvalidOperationException($"Expected native collection fault: {message}");
        }
        catch (BasicException error)
        {
            Require(context.Entered && error.Message == message && error.Span == span,
                $"Incorrect native collection fault: {error.Message} at {error.Span}; expected {message} at {span}.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
