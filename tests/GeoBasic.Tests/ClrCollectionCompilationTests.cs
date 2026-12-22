using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using GeoBasic.Core;

internal static class ClrCollectionCompilationTests
{
    private const string Workloads = """
        Function ArrayWork(size As Integer) As Integer
            Dim data = New Integer[size]
            For i As Integer = 0 To size - 1
                data[i] = i * 2 + 1
            Next i
            Dim alias = data
            Dim total As Integer = 0
            For Each value In data
                total = total + value
                alias[1] = 99
            Next value
            Return total + alias[1]
        End Function
        Function StringArray() As Integer
            Dim data = New String[2]
            data[1] = "ok"
            If data[0] = "" And data[1] = "ok" Then
                Return 5
            End If
            Return 0
        End Function
        Function ListWork(seed As Integer) As Integer
            Dim values = New List(Of Integer)()
            values.Add(seed)
            values.Append(7)
            values.Insert(1, 4)
            values[0] = values[0] + 2
            Dim copy = values.ToArray()
            values.RemoveAt(0)
            values.Remove(7)
            values.Add(8)
            Dim total As Integer = 0
            For Each value In values
                total = total + value
                values.Append(100)
            Next value
            If values.Contains(8) Then
                Return total + copy[0] + copy[1] + copy[2] + values.IndexOf(8) + values.Count
            End If
            Return 0
        End Function
        Function DoubleList() As Double
            Dim values = New List(Of Double)()
            values.Add(1)
            values.Insert(1, 2.5)
            values[0] = 4
            Return values[0] + values[1]
        End Function
        Function DictionaryWork() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(1, 5)
            table[1] = table[1] + 2
            table[2] = 9
            Return table[1] + table[2] + table.Count
        End Function
        Function OrderedWork() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(1, 10)
            table[2] = 20
            table.Add(3, 30)
            table.Remove(2)
            table[2] = 200
            table[1] = 11
            Dim keys = table.Keys()
            Dim values = table.Values()
            table.Clear()
            table.Add(9, 90)
            Dim total As Integer = 0
            For i As Integer = 0 To keys.Length - 1
                total = total * 1000 + keys[i] * 100 + values[i]
            Next i
            If table.ContainsKey(9) Then
                Return total + table.Count
            End If
            Return 0
        End Function
        Function EmptyLoop() As Integer
            Dim absent As Integer[]
            Dim unused = New Integer[1]
            For i As Integer = 0 To -1
                absent[i] = 7
            Next i
            Return 7
        End Function
        Print ArrayWork(4)
        Print StringArray()
        Print ListWork(3)
        Print DoubleList()
        Print DictionaryWork()
        Print OrderedWork()
        Print EmptyLoop()
        """;

    private const string ClassCollections = """
        Class Bucket
            Public Property Numbers As List(Of Integer)
            Public Property Table As Dictionary(Of Integer, Integer)
            Public Sub New()
                Me.Numbers = New List(Of Integer)()
                Me.Table = New Dictionary(Of Integer, Integer)()
                Me.Numbers.Add(5)
                Me.Table.Add(1, 10)
                Me.Table.Add(2, 20)
            End Sub
            Public Function ReplaceKey() As Integer
                Me.Table.Remove(1)
                Me.Table.Add(3, 30)
                Return 99
            End Function
            Public Function Reset() As Integer
                Me.Table = New Dictionary(Of Integer, Integer)()
                Me.Table[9] = 9
                Return 42
            End Function
            Public Function Shift() As Integer
                Me.Numbers.RemoveAt(0)
                Me.Numbers.Insert(0, 80)
                Return 91
            End Function
        End Class
        Function OrderAfterWrite() As Integer
            Dim bucket = New Bucket()
            bucket.Table[1] = bucket.ReplaceKey()
            Dim keys = bucket.Table.Keys()
            Return keys[0] * 100 + keys[1] * 10 + keys[2] + bucket.Table[1]
        End Function
        Function CapturedDictionary() As Integer
            Dim bucket = New Bucket()
            Dim alias = bucket.Table
            bucket.Table[1] = bucket.Reset()
            Return alias[1] + bucket.Table[9] + bucket.Numbers[0]
        End Function
        Function StableListAddress() As Integer
            Dim bucket = New Bucket()
            bucket.Numbers[0] = bucket.Shift()
            Return bucket.Numbers[0]
        End Function
        Function Escape() As List(Of Integer)
            Return New List(Of Integer)()
        End Function
        Function UsesExternal(values As List(Of Integer)) As Integer
            values.Add(1)
            Return values.Count
        End Function
        Print OrderAfterWrite()
        Print CapturedDictionary()
        Print StableListAddress()
        Print UsesExternal(Escape())
        """;

    private const string Faults = """
        Function BadLength() As Integer
            Dim data = New Integer[-1]
            Return data.Length
        End Function
        Function BadArray() As Integer
            Dim data As Integer[]
            Dim unused = New Integer[1]
            Return data[1 \ 0]
        End Function
        Function BadListReceiver() As Integer
            Dim values As List(Of Integer)
            Dim unused = New List(Of Integer)()
            values.Add(1 \ 0)
            Return 0
        End Function
        Function BadListIndex() As Integer
            Dim values = New List(Of Integer)()
            values.Add(7)
            values[9] = 1 \ 0
            Return 0
        End Function
        Function MissingKey() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(1, 5)
            Return table[2]
        End Function
        Function DuplicateKey() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(1, 5)
            table.Add(1, 8)
            Return 0
        End Function
        Function InvalidKey() As Integer
            Dim table = New Dictionary(Of Double, Integer)()
            Dim large As Double = 1e300 * 1e300
            Dim nan As Double = large - large
            table[nan] = 1 \ 0
            Return 0
        End Function
        Function MissingUpdate() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(1, 5)
            Dim key As Integer = 2
            table[key] = table[key] + 1
            Return 0
        End Function
        Function ArrayLoopBounds() As Integer
            Dim values = New Integer[2]
            For i As Integer = 0 To 2
                values[i] = i
            Next i
            Return 0
        End Function
        Function ReboundArray() As Integer
            Dim values = New Integer[2]
            For i As Integer = 0 To 1
                values = New Integer[1]
                values[i] = i
            Next i
            Return 0
        End Function
        Function ListLoopBounds() As Integer
            Dim values = New List(Of Integer)()
            values.Add(2)
            For i As Integer = 0 To 1
                values[i] = i
            Next i
            Return 0
        End Function
        Function ListMutationLoop() As Integer
            Dim values = New List(Of Integer)()
            values.Add(1)
            values.Add(2)
            For i As Integer = 0 To 1
                values.RemoveAt(0)
                values[i] = i
            Next i
            Return 0
        End Function
        Function OverflowUpdate() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(1, 9223372036854775807)
            Dim key As Integer = 1
            table[key] = table[key] + 1
            Return 0
        End Function
        Function GuardFaultOrder() As Integer
            Dim values = New Integer[1]
            For i As Integer = 0 To 1
                values[i] = 1 \ 0
            Next i
            Return 0
        End Function
        Function ChangedCounter() As Integer
            Dim values = New Integer[3]
            For i As Integer = 0 To 2
                i = i + 1
                values[i] = i
            Next i
            Return 0
        End Function
        """;

    private const string GuardedRanges = """
        Class ArraySource
            Public Property Values As Integer[]
            Public Sub New()
                Me.Values = New Integer[3]
            End Sub
            Public Function Replace(index As Integer) As Integer
                Me.Values = New Integer[1]
                Return index + 2
            End Function
        End Class
        Function ArrayCalls() As Integer
            Dim source = New ArraySource()
            Dim values = source.Values
            Dim i As Integer = -1
            For i = 0 To 2
                values[i] = source.Replace(i)
            Next i
            Return values[0] + values[1] + values[2] + i * 100
        End Function
        Function ListRange() As Integer
            Dim values = New List(Of Integer)()
            Dim alias = values
            For i As Integer = -2 To 3
                values.Append(i * 2)
            Next i
            Dim index As Integer = -1
            For index = 0 To 5
                values[index] = alias[index] + 1
            Next index
            alias.Add(17)
            Return values[0] + alias[5] + values[6] + index * 100
        End Function
        Function EmptyRangeCounter() As Integer
            Dim list As List(Of Integer)
            Dim values = New Integer[1]
            Dim i As Integer = 0
            For i = 9223372036854775807 To -1
                list.Add(i)
            Next i
            For i = i To -1
                values[i] = i
            Next i
            Return i
        End Function
        Function GuardedReturn() As Integer
            Dim values = New Integer[5]
            For i As Integer = 1 To 4
                values[i] = i * 4
                If i = 3 Then
                    Return values[i] + i
                End If
            Next i
            Return -1
        End Function
        Print ArrayCalls()
        Print ListRange()
        Print EmptyRangeCounter()
        Print GuardedReturn()
        """;

    internal static void ExecutionParity()
    {
        Verify(Workloads, "115\n5\n33\n6.5\n18\n111330401\n7");
        Verify(ClassCollections, "330\n56\n80\n1");
        Verify(DictionaryInsertRanges, "500\n2\n4\n7\n13\n10\n3");
        Verify(GuardedRanges, "309\n621\n9223372036854775807\n15");
        if (!RuntimeFeature.IsDynamicCodeSupported || !RuntimeFeature.IsDynamicCodeCompiled)
            return;

        var workloads = Check(Workloads);
        ExpectInteger(workloads, "ArrayWork", 115, VmValue.FromInteger(4));
        ExpectInteger(workloads, "StringArray", 5);
        ExpectInteger(workloads, "ListWork", 33, VmValue.FromInteger(3));
        var doubles = Compile(workloads, "DoubleList") ?? throw new InvalidOperationException("Expected direct Double list compilation.");
        Require(doubles.TryInvoke([], out var number) && number.Kind == VmValueKind.Double && number.DoubleValue == 6.5);
        ExpectInteger(workloads, "DictionaryWork", 18);
        ExpectInteger(workloads, "OrderedWork", 111330401);
        ExpectInteger(workloads, "EmptyLoop", 7);

        var guarded = Check(GuardedRanges);
        ExpectInteger(guarded, "ArrayCalls", 309);
        ExpectInteger(guarded, "ListRange", 621);
        ExpectInteger(guarded, "EmptyRangeCounter", long.MaxValue);
        ExpectInteger(guarded, "GuardedReturn", 15);

        var ranges = Check(DictionaryInsertRanges);
        ExpectInteger(ranges, "FreshRange", 500, VmValue.FromInteger(-2), VmValue.FromInteger(2));
        ExpectInteger(ranges, "ExtremeEnd", 2);
        ExpectInteger(ranges, "ExtremeStart", 4);
        ExpectInteger(ranges, "EmptyRange", 7);
        ExpectInteger(ranges, "AppendRange", 13);
        ExpectInteger(ranges, "ChangedCounter", 10);
        ExpectInteger(ranges, "PreviousKey", 3);
        var rangeFaults = Check(DictionaryInsertRangeFaults);
        ExpectFault(rangeFaults, "DuplicateAfterExisting", "Dictionary already contains this key.", 5, 15);
        ExpectFault(rangeFaults, "SameKey", "Dictionary already contains this key.", 13, 15);
        ExpectFault(rangeFaults, "NullReceiver", "Cannot access a member of Nothing.", 21, 9);
        ExpectFault(rangeFaults, "ValueOverflow", "Integer overflow.", 28, 24);
        ExpectFault(rangeFaults, "ReadBeforeInsert", "Dictionary key was not found.", 36, 27);

        var classes = Check(ClassCollections);
        var ordered = Compile(classes, "OrderAfterWrite") ?? throw new InvalidOperationException("Expected ordered direct class collection compilation.");
        Require(ordered.GeneratedTypes["Bucket"].GetField("Table")?.FieldType ==
            typeof(System.Collections.Generic.OrderedDictionary<long, long>));
        Require(ordered.TryInvoke([], out var orderedValue) && orderedValue.IntegerValue == 330);
        var captured = Compile(classes, "CapturedDictionary") ?? throw new InvalidOperationException("Expected direct class collection compilation.");
        var bucket = captured.GeneratedTypes["Bucket"];
        Require(bucket.GetField("Numbers")?.FieldType == typeof(List<long>));
        var tableType = bucket.GetField("Table")?.FieldType;
        Require(tableType == typeof(Dictionary<long, long>));
        Require(captured.TryInvoke([], out var capturedValue) && capturedValue.IntegerValue == 56);
        Require(Compile(classes, "StableListAddress") is null && Compile(classes, "Escape") is null && Compile(classes, "UsesExternal") is null);

        var faults = Check(Faults);
        ExpectFault(faults, "BadLength", "Array length must be between 0 and 1000000.", 2, 16);
        ExpectFault(faults, "BadArray", "Cannot index Nothing.", 8, 12);
        ExpectFault(faults, "BadListReceiver", "Cannot access a member of Nothing.", 13, 5);
        ExpectFault(faults, "BadListIndex", "List index 9 is out of bounds for count 1.", 19, 11);
        ExpectFault(faults, "MissingKey", "Dictionary key was not found.", 25, 17);
        ExpectFault(faults, "DuplicateKey", "Dictionary already contains this key.", 30, 11);
        ExpectFault(faults, "InvalidKey", "Invalid dictionary key.", 37, 10);
        ExpectFault(faults, "MissingUpdate", "Dictionary key was not found.", 44, 23);
        ExpectFault(faults, "ArrayLoopBounds", "Array index 2 is out of bounds for length 2.", 50, 15);
        ExpectFault(faults, "ReboundArray", "Array index 1 is out of bounds for length 1.", 58, 15);
        ExpectFault(faults, "ListLoopBounds", "List index 1 is out of bounds for count 1.", 66, 15);
        ExpectFault(faults, "ListMutationLoop", "List index 1 is out of bounds for count 0.", 76, 15);
        ExpectFault(faults, "OverflowUpdate", "Integer overflow.", 84, 29);
        ExpectFault(faults, "GuardFaultOrder", "Division by zero.", 90, 23);
        ExpectFault(faults, "ChangedCounter", "Array index 3 is out of bounds for length 3.", 98, 15);

        var code = BytecodeCompiler.Compile(workloads);
        using var output = new StringWriter();
        var execution = new Interpreter.Execution(workloads, output, TextReader.Null);
        execution.AddBytecode(code);
        execution.Run();
        var targets = (IDictionary)typeof(Interpreter.Execution).GetField("routineCallTargets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(execution)!;
        foreach (var routine in workloads.Routines)
        {
            var target = targets[routine]!;
            Require(target.GetType().GetField("directClass", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target) is ClrClassRoutine);
        }
    }

    private const string DictionaryInsertRanges = """
        Function FreshRange(first As Integer, last As Integer) As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            Dim alias = table
            For i As Integer = first To last
                alias.Add(i, i \ 2)
            Next i
            Return table.Count * 100 + table[first] + table[last]
        End Function
        Function ExtremeEnd() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            For i As Integer = 9223372036854775806 To 9223372036854775807
                table.Add(i, 1)
            Next i
            Return table.Count
        End Function
        Function ExtremeStart() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            Dim first = -9223372036854775807 - 1
            For i As Integer = first To first + 3
                table.Add(i, 1)
            Next i
            Return table.Count
        End Function
        Function EmptyRange() As Integer
            Dim table As Dictionary(Of Integer, Integer)
            Dim unused = New Dictionary(Of Integer, Integer)()
            For i As Integer = 0 To -1
                table.Add(i, 1 \ 0)
            Next i
            Return 7
        End Function
        Function AppendRange() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(0, 10)
            For i As Integer = 1 To 2
                table.Add(i, i)
            Next i
            Return table[0] + table[1] + table[2]
        End Function
        Function ChangedCounter() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            For i As Integer = 0 To 3
                i = i + 1
                table.Add(i, 5)
            Next i
            Return table[1] + table[3]
        End Function
        Function PreviousKey() As Integer
            Dim table = New Dictionary(Of Integer, Boolean)()
            Dim alias = table
            For i As Integer = 0 To 2
                alias.Add(i, i = 0 Or table[i - 1])
            Next i
            If table[2] Then
                Return table.Count
            End If
            Return 0
        End Function
        Print FreshRange(-2, 2)
        Print ExtremeEnd()
        Print ExtremeStart()
        Print EmptyRange()
        Print AppendRange()
        Print ChangedCounter()
        Print PreviousKey()
        """;

    private const string DictionaryInsertRangeFaults = """
        Function DuplicateAfterExisting() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            table.Add(1, 4)
            For i As Integer = 0 To 2
                table.Add(i, i)
            Next i
            Return 0
        End Function
        Function SameKey() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            Dim key As Integer = 1
            For i As Integer = 0 To 2
                table.Add(key, i)
            Next i
            Return 0
        End Function
        Function NullReceiver() As Integer
            Dim table As Dictionary(Of Integer, Integer)
            Dim unused = New Dictionary(Of Integer, Integer)()
            For i As Integer = 0 To 1
                table.Add(i, 1 \ 0)
            Next i
            Return 0
        End Function
        Function ValueOverflow() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            For i As Integer = 9223372036854775806 To 9223372036854775806
                table.Add(i, i + 2)
            Next i
            Return 0
        End Function
        Function ReadBeforeInsert() As Integer
            Dim table = New Dictionary(Of Integer, Integer)()
            Dim alias = table
            For i As Integer = 0 To 1
                alias.Add(i, table[i])
            Next i
            Return 0
        End Function
        """;

    private static ProgramSyntax Check(string source)
    {
        var syntax = Parser.Parse(source, "direct-collections.bas");
        TypeChecker.Check(syntax);
        return syntax;
    }

    private static ClrClassRoutine? Compile(ProgramSyntax syntax, string name) =>
        ClrClassCompiler.TryCompile(syntax.Routines.Single(routine => routine.Name == name),
            syntax.Classes.ToDictionary(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase));

    private static void ExpectInteger(ProgramSyntax syntax, string name, long expected, params VmValue[] arguments)
    {
        var compiled = Compile(syntax, name) ?? throw new InvalidOperationException($"Expected direct CLR collection compilation of {name}.");
        Require(compiled.TryInvoke(arguments, out var value) && value.Kind == VmValueKind.Integer && value.IntegerValue == expected);
    }

    private static void ExpectFault(ProgramSyntax syntax, string name, string message, int line, int column)
    {
        var compiled = Compile(syntax, name) ?? throw new InvalidOperationException($"Expected direct CLR collection compilation of {name}.");
        try
        {
            compiled.TryInvoke([], out _);
        }
        catch (BasicException error)
        {
            if (error.Message == message && error.Span.Line == line && error.Span.Column == column && error.Span.SourceName == "direct-collections.bas")
                return;
            throw new InvalidOperationException($"{name} faulted at {error.Span}: {error.Message}, expected {line}:{column}: {message}");
        }
        throw new InvalidOperationException($"Expected a language fault from {name}.");
    }

    private static void Verify(string source, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-direct-collections-");
        try
        {
            var path = Path.Combine(directory.FullName, "main.bas");
            var compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            foreach (var file in new[] { path, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(file, output);
                var actual = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n');
                if (actual != expected)
                    throw new InvalidOperationException($"{Path.GetExtension(file)} expected:\n{expected}\nactual:\n{actual}");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Direct CLR collection semantics or engagement failed.");
    }
}
