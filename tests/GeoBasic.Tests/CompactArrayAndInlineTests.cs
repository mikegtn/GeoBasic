using GeoBasic.Core;

internal static class CompactArrayAndInlineTests
{
    public static void ExecutionParity()
    {
        CompactStorage();
        InlineEngagement();
        VerifyProgram("inline lexical isolation, nested arguments and early return", """
            Function Advance(value As Integer, stride As Integer) As Integer
                Dim total As Integer = 0
                Dim i As Integer = 0
                While i < 2
                    If value < 0 Then
                        Return -1
                    End If
                    Dim value As Integer = value + i
                    total = total + value
                    i = i + 1
                End While
                For i As Integer = 1 To 2 Step stride
                    total = total + i
                Next i
                Return total
            End Function
            Function Offset(value As Integer) As Integer
                Return value + 1
            End Function
            Dim total As Integer = 0
            Dim value As Integer = 2
            Dim stride As Integer = 1
            Dim i As Integer = 0
            Dim data = New Integer[3]
            While i < data.Length
                If i < 2 Then
                    data[i] = Advance(Offset(value + i), stride)
                Else
                    data[i] = Advance(-1, stride)
                End If
                total = total + data[i]
                i = i + 1
            End While
            Print total
            Print value
            Print stride
            Print i
            Print data[0]
            Print data[1]
            Print data[2]
            """, "21\n2\n1\n3\n10\n12\n-1");

        VerifyProgram("inlined callee overflow preserves caller mutations", """
            Function AddOne(n As Integer) As Integer
                Return n + 1
            End Function
            Dim i As Integer = 0
            Dim total As Integer = 10
            Dim data = New Integer[2]
            Dim alias = data
            Try
                While i < 2
                    data[i] = data[i] + 7
                    total = total + 5
                    i = i + 1
                    total = AddOne(AddOne(9223372036854775806))
                End While
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
                Print i
                Print total
                Print alias[0]
                Print alias[1]
            End Try
            """, "Integer overflow.\n2\n14\n1\n15\n7\n0");

        VerifyProgram("inline zero-step fault preserves precise callee span", """
            Function Add(value As Integer, stride As Integer) As Integer
                Dim total As Integer = value
                For i As Integer = 1 To 3 Step stride
                    total = total + i
                Next i
                Return total
            End Function
            Dim i As Integer = 0
            Dim total As Integer = 10
            Dim data = New Integer[1]
            Try
                While i < 1
                    data[i] = data[i] + 9
                    i = i + 1
                    total = Add(total, 0)
                End While
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
                Print i
                Print total
                Print data[0]
            End Try
            """, "For Step cannot be zero.\n3\n5\n1\n10\n9");

        VerifyProgram("compact arrays and held addresses across calls", """
            Type Point
                X As Integer
                Y As Integer
            End Type
            Function Shift(values As Integer[], index As Integer) As Integer
                values[index] = values[index] + 10
                Return values[index] + 1
            End Function
            Function Change(points As Point[]) As Integer
                Dim replacement As Point
                replacement.Y = 42
                points[0] = replacement
                Return 7
            End Function
            Dim values = New Integer[2]
            Dim alias = values
            values[0] = 1
            values[0] = Shift(alias, 0)
            Print values[0]
            Dim copy = ArrayCopy(values)
            alias[0] = 99
            Print copy[0]
            Print alias[0]
            Dim points = New Point[1]
            points[0].X = Change(points)
            Print points[0].X
            Print points[0].Y
            Dim optional = New Integer?[2]
            optional[0] = -9223372036854775808
            Print optional[0]
            Print optional[1] = Nothing
            optional[0] = Nothing
            Print optional[0] = Nothing
            """, "12\n12\n99\n7\n42\n-9223372036854775808\nTrue\nTrue");

        VerifyProgram("inline depth guard", """
            Function Increment(n As Integer) As Integer
                Return n + 1
            End Function
            Function Recur(n As Integer) As Integer
                If n = 1 Then
                    Dim i As Integer = 0
                    While i < 1
                        i = Increment(i)
                    End While
                    Return i
                End If
                Return Recur(n - 1)
            End Function
            Print Recur(255)
            Try
                Print Recur(256)
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
            End Try
            """, "1\nRoutine nesting limit of 256 exceeded.\n8\n17");

        InlineDebuggerParity();
    }

    private static void CompactStorage()
    {
        var span = new SourceSpan(7, 11) { SourceName = "compact-array.bas" };
        object? NoDefault(string _) => throw new InvalidOperationException("Primitive VM default factory must zero-fill without callbacks.");
        var integers = BasicArray.CreateDefaultVmArray("Integer", 3, NoDefault, span);
        Require(integers.Length == 3 && integers.Values.SequenceEqual(new object?[] { 0L, 0L, 0L }),
            "Compact Integer arrays must have zero-filled defaults and correct enumeration.");
        int index = integers.CheckIndex(1, span);
        integers.WriteIntegerAt(index, long.MinValue);
        var integerAddress = integers.ElementAt(index, span);
        Require(Equals(integerAddress.Value, long.MinValue) && ReferenceEquals(integerAddress, integers.ElementAt(index, span)),
            "A direct compact write must be visible through the stable ordinary element address.");
        integerAddress.AssignVmValue(VmValue.FromInteger(long.MaxValue));
        Require(integers.ReadIntegerAt(index) == long.MaxValue && integers.ReadVmValueAt(index).IntegerValue == long.MaxValue,
            "An ordinary element write must be visible through the compact read accessors.");
        var detached = integerAddress.Copy();
        integers.AssignVmValueAt(index, VmValue.FromInteger(42));
        Require(Equals(integerAddress.Value, 42L) && Equals(detached.Value, long.MaxValue),
            "Copying an element address must retain the value without aliasing its storage.");
        Require(integers.Values.SequenceEqual(new object?[] { 0L, 42L, 0L }), "Enumeration missed a compact write.");
        VerifyArrayBounds(() => integers.CheckIndex(-1, span), "Array index -1 is out of bounds for length 3.", span);
        VerifyArrayBounds(() => integers.ElementAt(long.MaxValue, span),
            $"Array index {long.MaxValue} is out of bounds for length 3.", span);
        VerifyArrayBounds(() => BasicArray.CreateDefaultVmArray("Integer", BasicArray.MaxLength + 1L, NoDefault, span),
            $"Array length must be between 0 and {BasicArray.MaxLength}.", span);

        var flags = BasicArray.CreateDefaultVmArray("Boolean", 2, NoDefault, span);
        Require(flags.Values.SequenceEqual(new object?[] { false, false }), "Compact Boolean defaults are incorrect.");
        flags.WriteBooleanAt(0, true);
        var flagAddress = flags.ElementAt(0, span);
        Require(Equals(flagAddress.Value, true) && flags.ReadBooleanAt(0), "Compact Boolean read/write coherence failed.");
        flagAddress.Assign(false);
        flags.ElementAt(1, span).AssignVmValue(VmValue.FromBoolean(true));
        Require(!flags.ReadBooleanAt(0) && flags.Values.SequenceEqual(new object?[] { false, true }),
            "Compact Boolean wrapper assignments were not visible through enumeration.");

        var floating = BasicArray.CreateDefaultVmArray("Double", 3, NoDefault, span);
        Require(floating.Values.SequenceEqual(new object?[] { 0.0, 0.0, 0.0 }), "Compact Double defaults are incorrect.");
        floating.WriteIntegerAt(0, long.MaxValue);
        Require(floating.ReadDoubleAt(0) == (double)long.MaxValue && floating.ReadVmValueAt(0).Kind == VmValueKind.Double,
            "Compact Double storage failed to widen an Integer assignment.");
        floating.WriteDoubleAt(1, -0.0);
        Require(BitConverter.DoubleToInt64Bits((double)floating.ElementAt(1, span).Value!) == long.MinValue,
            "Compact Double storage lost the sign of zero.");
        const long nanBits = unchecked((long)0x7ff8000000000123UL);
        var nan = BitConverter.Int64BitsToDouble(nanBits);
        floating.ElementAt(2, span).AssignVmValue(VmValue.FromDouble(nan));
        Require(BitConverter.DoubleToInt64Bits(floating.ReadDoubleAt(2)) == nanBits &&
            BitConverter.DoubleToInt64Bits((double)floating.Values.Last()!) == nanBits,
            "Compact Double storage lost the NaN payload.");
        floating.ElementAt(0, span).AssignVmValue(VmValue.FromInteger(9));
        Require(floating.ReadDoubleAt(0) == 9.0, "Double element wrapper failed to widen an Integer assignment.");

        var legacy = BasicArray.FromValues("Integer", new object?[] { 7L, 8L }, span);
        var legacyAddress = legacy.ElementAt(0, span);
        legacy.WriteIntegerAt(0, long.MinValue);
        Require(Equals(legacyAddress.Value, long.MinValue) && legacy.ReadIntegerAt(0) == long.MinValue,
            "Direct array access must also work with legacy boxed elements.");
        legacyAddress.AssignVmValue(VmValue.FromInteger(long.MaxValue));
        Require(ReferenceEquals(legacy.ElementAt(0, span), legacyAddress) &&
            legacy.ReadVmValueAt(0).IntegerValue == long.MaxValue, "Legacy element address semantics changed.");

        int callbacks = 0;
        var initialized = new BasicArray("Integer", 3, _ => (long)++callbacks, span, useVmStorage: true);
        Require(callbacks == 3 && initialized.Values.SequenceEqual(new object?[] { 1L, 2L, 3L }),
            "Generic compact array construction changed default callback order or values.");
        callbacks = 0;
        var mixed = new BasicArray("Integer", 3, _ => ++callbacks == 2 ? null : (object)(long)callbacks, span, useVmStorage: true);
        Require(callbacks == 3 && mixed.Values.SequenceEqual(new object?[] { 1L, null, 3L }),
            "A default callback requiring ordinary cells was evaluated twice or lost values.");

        var optional = BasicArray.CreateDefaultVmArray("Integer?", 2, _ => null, span);
        optional.AssignVmValueAt(0, VmValue.FromInteger(long.MinValue));
        Require(Equals(optional.ElementAt(0, span).Value, long.MinValue) && optional.ElementAt(1, span).Value is null,
            "Nullable arrays conflated Int64 minimum with Nothing.");
        optional.AssignVmValueAt(0, default);
        Require(optional.Values.All(value => value is null), "Nullable array Nothing assignment failed.");

        BasicRecord CreatePoint(long x)
        {
            var point = new BasicRecord("Point");
            point.Fields.Add("X", new Cell("Integer", x));
            return point;
        }
        var records = BasicArray.CreateDefaultVmArray("Point", 2, _ => CreatePoint(0), span);
        var recordAddress = records.ElementAt(0, span);
        var record = (BasicRecord)recordAddress.Value!;
        var field = record.Fields["X"];
        records.AssignVmValueAt(0, VmValue.FromObject(CreatePoint(12)));
        Require(ReferenceEquals(records.ElementAt(0, span), recordAddress) && ReferenceEquals(record.Fields["X"], field) &&
            Equals(field.Value, 12L), "Record cell reassignment lost an already evaluated field address.");
        var recordCopy = (BasicRecord)records.ReadVmValueAt(0).ToObject()!;
        field.Assign(17L);
        Require(Equals(recordCopy.Fields["X"].Value, 12L) &&
            Equals(((BasicRecord)records.ElementAt(1, span).Value!).Fields["X"].Value, 0L),
            "Record reads and defaults lost value-copy semantics.");

        ConcurrentArrayAddresses(span, NoDefault);
    }

    private static void VerifyArrayBounds(Action action, string message, SourceSpan span)
    {
        try
        {
            action();
        }
        catch (BasicException error)
        {
            Require(error.Message == message && error.Span == span, "Array bounds or length diagnostic lost its source span.");
            return;
        }
        throw new InvalidOperationException("Expected an array bounds or length error.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void ConcurrentArrayAddresses(SourceSpan span, Func<string, object?> noDefault)
    {
        var data = BasicArray.CreateDefaultVmArray("Integer", 2, noDefault, span);
        var addresses = new Cell[128];
        Parallel.For(0, addresses.Length, i => addresses[i] = data.ElementAt(1, span));
        var held = addresses[0];
        Require(addresses.All(address => ReferenceEquals(held, address)),
            "Concurrent element-address publication returned different cell identities for one index.");
        Require(!ReferenceEquals(held, data.ElementAt(0, span)), "Separate compact array indices shared an address.");

        const long first = unchecked((long)0x13579bdf2468ace0UL);
        const long second = unchecked((long)0xfedcba9876543210UL);
        data.WriteIntegerAt(1, first);
        static bool Valid(long value) => value is first or second;
        Parallel.Invoke(
            () => { for (int i = 0; i < 20000; i++) data.WriteIntegerAt(1, i % 2 == 0 ? first : second); },
            () => { for (int i = 0; i < 20000; i++) held.AssignVmValue(VmValue.FromInteger(i % 2 == 0 ? second : first)); },
            () =>
            {
                for (int i = 0; i < 20000; i++)
                    Require(Valid(data.ReadIntegerAt(1)) && Valid(held.ReadVmValue().IntegerValue),
                        "Concurrent direct/wrapper Int64 reads observed a torn value.");
            });
        data.WriteIntegerAt(1, second);
        Require(Equals(held.Value, second), "Retained address lost visibility after concurrent direct writes.");
    }
    private static void InlineEngagement()
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ||
            !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return;

        var syntax = Parser.Parse("""
            Function Leaf(value As Integer) As Integer
                Dim i As Integer = 0
                While i < 1
                    If value < 0 Then
                        Return -1
                    End If
                    value = value + 1
                    i = i + 1
                End While
                Return value
            End Function
            Function Sum(value As Integer) As Integer
                Dim total As Integer = value
                For i As Integer = 1 To 2
                    total = total + i
                Next i
                Return total
            End Function
            Dim value As Integer = 2
            Dim total As Integer = 0
            Dim i As Integer = 0
            Dim data = New Integer[3]
            While i < 3
                If i < 2 Then
                    data[i] = Leaf(Sum(value + i))
                Else
                    data[i] = Leaf(-1)
                End If
                total = total + data[i]
                i = i + 1
            End While
            """);
        TypeChecker.Check(syntax);
        var scopeTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["value"] = "Integer", ["total"] = "Integer", ["i"] = "Integer", ["data"] = "Integer[]"
        };
        NativeCallSignature? Resolve(string name)
        {
            var routine = syntax.Routines.FirstOrDefault(candidate => candidate.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (routine is null || PrimitiveRoutine.TryCompile(routine) is null)
                return null;
            return new NativeCallSignature(routine.Name, routine.Parameters.Select(parameter => parameter.TypeName).ToArray(), routine.ReturnType!)
            {
                Leaf = routine
            };
        }
        var loop = syntax.Statements.OfType<WhileStmt>().Single();
        var block = NativeBlock.TryCompileLoop(loop, name => scopeTypes.GetValueOrDefault(name), Resolve) ??
            throw new InvalidOperationException("Expected native block with verified inline leaves.");
        var data = BasicArray.CreateDefaultVmArray("Integer", 3, _ => 0L, loop.Span);
        var cells = new Dictionary<string, Cell>(StringComparer.OrdinalIgnoreCase)
        {
            ["value"] = new Cell("Integer", VmValue.FromInteger(2)),
            ["total"] = new Cell("Integer", VmValue.FromInteger(0)),
            ["i"] = new Cell("Integer", VmValue.FromInteger(0)),
            ["data"] = new Cell("Integer[]", data)
        };
        // Retain call metadata for routine depth checks but provide no dynamic call
        // sites. Successful execution proves every eligible invocation was inlined.
        Require(block.Calls.Count > 0, "Inline call metadata was unexpectedly discarded.");
        var context = new NativeBlockContext(block.Bindings.Select(binding => cells[binding.Name]).ToArray(), [], block.Locations);
        Require(block.TryInvoke(context, out _) && context.Entered &&
            Equals(cells["value"].Value, 2L) && Equals(cells["total"].Value, 12L) && Equals(cells["i"].Value, 3L) &&
            data.Values.SequenceEqual(new object?[] { 6L, 7L, -1L }),
            "Inlined nested calls did not preserve lexical isolation, control flow and compact array writes.");

        var faultSyntax = Parser.Parse("""
            Function Fail(value As Integer) As Integer
                Return value Mod 0
            End Function
            Dim i As Integer = 0
            Dim data = New Integer[1]
            While i < 1
                data[i] = 7
                i = i + 1
                i = Fail(i)
            End While
            """);
        TypeChecker.Check(faultSyntax);
        var failingLeaf = faultSyntax.Routines.Single();
        Require(PrimitiveRoutine.TryCompile(failingLeaf) is not null, "The faulting pure leaf must be eligible before evaluation.");
        var faultLoop = faultSyntax.Statements.OfType<WhileStmt>().Single();
        var faultBlock = NativeBlock.TryCompileLoop(faultLoop, name => scopeTypes.GetValueOrDefault(name),
            name => new NativeCallSignature(name, ["Integer"], "Integer") { Leaf = failingLeaf }) ??
            throw new InvalidOperationException("Expected native block with a checked faulting inline leaf.");
        var faultData = BasicArray.CreateDefaultVmArray("Integer", 1, _ => 0L, faultLoop.Span);
        cells["data"] = new Cell("Integer[]", faultData);
        cells["i"] = new Cell("Integer", VmValue.FromInteger(0));
        var faultContext = new NativeBlockContext(faultBlock.Bindings.Select(binding => cells[binding.Name]).ToArray(), [], faultBlock.Locations);
        try
        {
            faultBlock.TryInvoke(faultContext, out _);
            throw new InvalidOperationException("Inlined division by zero was lost.");
        }
        catch (BasicException error)
        {
            Require(faultContext.Entered && error.Message == "Division by zero." &&
                error.Span == ((ReturnStmt)failingLeaf.Body.Single()).Value!.Span &&
                Equals(cells["i"].Value, 1L) && faultData.ReadIntegerAt(0) == 7,
                "Inlined fault lost the callee operator span or earlier live writes.");
        }
    }
    private static void InlineDebuggerParity()
    {
        WithProgram("debugger entering an otherwise inlineable leaf", """
            Function Increment(n As Integer) As Integer
                Return n + 1
            End Function
            Dim n As Integer = 0
            While n < 2
                n = Increment(n)
            End While
            Print n
            """, (path, compiled) =>
        {
            using var interpreted = new StringWriter();
            using var bytecode = new StringWriter();
            var interpretedTrace = new Trace();
            var bytecodeTrace = new Trace();
            BasicEngine.PrepareDebugFile(path).Run(interpreted, null, interpretedTrace);
            BasicEngine.PrepareDebugFile(compiled).Run(bytecode, null, bytecodeTrace);
            if (interpreted.ToString().TrimEnd() != "2" || interpreted.ToString() != bytecode.ToString() ||
                !interpretedTrace.Entries.SequenceEqual(bytecodeTrace.Entries) ||
                bytecodeTrace.Entries.Count(entry => entry.Line == 2 && entry.Depth == 2 && entry.Name == "Increment") != 2)
                throw new InvalidOperationException("Inlining changed debugger call frames or statement stops.");
        });
    }

    private sealed class Trace : IBasicDebugger
    {
        internal List<(int Line, int Depth, string Name, string Values)> Entries { get; } = [];
        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            var frame = getFrames()[0];
            string values = string.Join(",", frame.Variables.Select(variable => $"{variable.Name}:{variable.Type}={variable.Value}"));
            Entries.Add((location.Line, depth, frame.Name, values));
        }
    }

    private static void VerifyProgram(string name, string source, string expected)
    {
        WithProgram(name, source, (path, compiled) =>
        {
            foreach (string input in new[] { path, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(input, output);
                string actual = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n');
                if (actual != expected)
                    throw new InvalidOperationException($"{Path.GetExtension(input)} expected:\n{expected}\nactual:\n{actual}");
            }
        });
    }

    private static void WithProgram(string name, string source, Action<string, string> verify)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-compact-inline-");
        try
        {
            string path = Path.Combine(directory.FullName, "main.bas");
            string compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            verify(path, compiled);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"{name}: {error.Message}", error);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
