using GeoBasic.Core;

internal static class OptimizedExecutionTests
{
    // Executing an instruction must not allocate. A closure in the VM's loop
    // once created an environment for every instruction of every program.
    private static void InstructionLoopAllocation()
    {
        static long Measure(int iterations)
        {
            var syntax = Parser.Parse($"""
                Dim count As Integer = 0
                Dim flag As Integer? = 1
                While count < {iterations}
                    If flag <> Nothing Then
                        count = count + 1
                    End If
                End While
                Print count
                """);
            TypeChecker.Check(syntax);
            var code = BytecodeCompiler.Compile(syntax);
            using var output = new StringWriter();
            long before = GC.GetAllocatedBytesForCurrentThread();
            Interpreter.Execute(syntax, output, null, code);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (output.ToString().Trim() != iterations.ToString())
                throw new InvalidOperationException("Instruction allocation fixture produced the wrong result.");
            return allocated;
        }

        Measure(10);
        long perIteration = (Measure(21_000) - Measure(1_000)) / 20_000;
        if (perIteration > 100)
            throw new InvalidOperationException($"The instruction loop allocated {perIteration} bytes per iteration.");
    }

    public static void ExecutionParity()
    {
        PrimitiveRoutineEngagement();
        PrimitiveStorageAndPlan();
        LegacyArtifactCompatibility();
        PrimitiveDebuggerParity();
        InstructionLoopAllocation();
        VerifyProgram("primitive local scopes", """
            Function Scoped(seed As Integer) As Integer
                Dim total As Integer = 0
                Dim i As Integer = 0
                While i < 3
                    Dim fresh As Integer
                    fresh = fresh + 1
                    If i = 1 Then
                        Dim Seed As Integer = seed + 100
                        total = total + Seed + fresh
                    Else
                        Dim seed As Integer = seed + 10
                        total = total + seed + fresh
                    End If
                    i = i + 1
                End While
                Dim n As Integer = 50
                For n As Integer = 1 To 3
                    Dim fresh As Integer
                    fresh = fresh + n
                    total = total + fresh
                Next n
                For n = 2 To 4 Step 2
                    total = total + n
                Next n
                Return total + n + seed
            End Function
            Print Scoped(5)
            Print Scoped(5)
            Print Scoped(0)
            """, "161\n161\n141");

        VerifyProgram("nested fallback scopes", """
            Dim items = New Integer[2]
            items[0] = 2
            items[1] = 3
            Dim value As Integer = 7
            Dim total As Integer = 0
            For Each value As Integer In items
                Try
                    Dim previous As Integer = value
                    If previous = 3 Then
                        Throw "retry"
                    End If
                    total = total + previous
                Catch problem
                    Dim value As Integer = value + 10
                    total = total + value
                Finally
                    Dim value As Integer = value + 100
                    total = total + value
                End Try
            Next value
            Print value
            Print total
            """, "7\n220");

        VerifyProgram("primitive calls and numeric boundary values", """
            Function Fib(n As Integer) As Integer
                If n < 2 Then
                    Return n
                End If
                Return Fib(n - 1) + Fib(n - 2)
            End Function
            Function AndGuard(enabled As Boolean, divisor As Integer) As Boolean
                Return enabled And (10 \ divisor > 0)
            End Function
            Function OrGuard(enabled As Boolean, divisor As Integer) As Boolean
                Return enabled Or (10 \ divisor > 0)
            End Function
            Function Wide(value As Integer) As Double
                Dim number As Double = value
                number = number + 0.5
                Return number
            End Function
            Function Greater(left As Integer, right As Integer) As Boolean
                Return left > right
            End Function
            Function Remainder(left As Integer, right As Integer) As Integer
                Return left Mod right
            End Function
            Function Identity(value As Integer?) As Integer?
                Return value
            End Function
            Print Fib(10)
            Print AndGuard(False, 0)
            Print OrGuard(True, 0)
            Print AndGuard(True, 2)
            Print OrGuard(False, -2)
            Print Wide(7)
            Print Greater(9223372036854775807, 9223372036854775806)
            Print Remainder(-9223372036854775808, -1)
            Print Remainder(-7, 3)
            Print Identity(Nothing) = Nothing
            Print Identity(-9223372036854775808)
            Print Identity(9223372036854775807)
            """, "55\nFalse\nTrue\nTrue\nFalse\n7.5\nTrue\n0\n-1\nTrue\n-9223372036854775808\n9223372036854775807");

        VerifyProgram("primitive calls with writable addresses and record copies", """
            Type Point
                X As Integer
                Y As Integer
            End Type
            Class Box
                Public Property Value As Integer
            End Class
            Function Increment(value As Integer) As Integer
                Return value + 1
            End Function
            Function ChangePoint(value As Point) As Integer
                value.X = Increment(value.X)
                Return value.X
            End Function
            Function ChangeReferences(values As Point[], box As Box) As Integer
                Dim copy = values[0]
                copy.Y = 88
                values[0] = copy
                box.Value = Increment(box.Value)
                Return box.Value
            End Function
            Dim values = New Point[1]
            values[0].X = 5
            Dim box = New Box()
            box.Value = 41
            Dim boxAlias = box
            Print ChangePoint(values[0])
            Print values[0].X
            values[0].X = ChangeReferences(values, box)
            Print values[0].X
            Print values[0].Y
            Print boxAlias.Value
            """, "6\n5\n42\n88\n42");

        VerifyProgram("bytecode callbacks during primitive work", """
            Class Gate
                Public Property Value As Integer
                Public Property Result As Integer
                Public Function Work() As Integer
                    While Me.Value = 0
                    End While
                    Return Me.Value
                End Function
                Public Sub Complete(value As Integer)
                    Me.Result = value
                End Sub
            End Class
            Sub Launch(gate As Gate)
                Async(gate.Work() As Integer, gate.Complete)
            End Sub
            Function Accumulate(n As Integer) As Integer
                Dim total As Integer = 0
                For i As Integer = 1 To n
                    total = total + i
                Next i
                Return total
            End Function
            Sub Done(value As Integer)
                Print value
            End Sub
            Dim gate = New Gate()
            Launch(gate)
            gate.Value = 9223372036854775807
            Dim deadline = UtcNow() + Seconds(3)
            While gate.Result = 0 And UtcNow() < deadline
                Dim result = Accumulate(10)
            End While
            Print gate.Result
            Wait(Accumulate(10) As Integer, Done, Seconds(3))
            Print Accumulate(10)
            """, "9223372036854775807\n55\n55");

        VerifyError("addition overflow", """
            Function AddOne(value As Integer) As Integer
                Return value + 1
            End Function
            Print AddOne(9223372036854775807)
            """, "overflow", 2);
        VerifyError("negation overflow", """
            Function Negate(value As Integer) As Integer
                Return -value
            End Function
            Print Negate(-9223372036854775808)
            """, "overflow", 2);
        VerifyError("integer division overflow", """
            Function Divide(value As Integer, divisor As Integer) As Integer
                Return value \ divisor
            End Function
            Print Divide(-9223372036854775808, -1)
            """, "overflow", 2);
        VerifyError("remainder division by zero", """
            Function Remainder(value As Integer, divisor As Integer) As Integer
                Return value Mod divisor
            End Function
            Print Remainder(42, 0)
            """, "division by zero", 2);
        VerifyError("recursive depth", """
            Function Recur(value As Integer) As Integer
                Return Recur(value + 1)
            End Function
            Print Recur(0)
            """, "nesting limit", 2);
    }

    private static void PrimitiveRoutineEngagement()
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ||
            !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return;

        var syntax = Parser.Parse("""
            Function Scoped(seed As Integer, enabled As Boolean) As Integer
                Dim total As Integer = 0
                Dim n As Integer = seed
                While n < seed + 3
                    Dim fresh As Integer
                    fresh = fresh + 1
                    If enabled Then
                        Dim seed As Integer = seed + n
                        total = total + seed + fresh
                    Else
                        total = total + fresh
                    End If
                    n = n + 1
                End While
                Return total
            End Function
            Function Add(a As Integer, b As Integer) As Integer
                Return a + b
            End Function
            Function Guard(enabled As Boolean, divisor As Integer) As Boolean
                Return enabled And (1 \ divisor > 0)
            End Function
            Function Remainder(value As Integer, divisor As Integer) As Integer
                Return value Mod divisor
            End Function
            Function LiteralRemainder(value As Integer) As Integer
                Return value Mod 3
            End Function
            Function LiteralZeroRemainder(value As Integer) As Integer
                Return value Mod 0
            End Function
            Function LiteralBoundary(value As Integer) As Integer
                Dim n As Integer = 0
                For n = value To value Step 2
                Next n
                Return n
            End Function
            Function DefaultBoundary(value As Integer) As Integer
                Dim n As Integer = 0
                For n = value To value
                Next n
                Return n
            End Function
            Function ChangedCounter(value As Integer) As Integer
                Dim n As Integer = 0
                For n = value To value Step 2
                    n = 9223372036854775807
                Next n
                Return n
            End Function
            Function Boundary(value As Integer, stride As Integer) As Integer
                Dim n As Integer = 0
                For n = value To value Step stride
                Next n
                Return n
            End Function
            Function HasSideEffects(value As Integer) As Integer
                Print value
                Return value
            End Function
            Function Calls(value As Integer) As Integer
                Return Add(value, 1)
            End Function
            Function Recursive(value As Integer) As Integer
                Return Recursive(value + 1)
            End Function
            """);
        TypeChecker.Check(syntax);

        PrimitiveRoutine Compile(string name) =>
            PrimitiveRoutine.TryCompile(syntax.Routines.Single(routine => routine.Name == name)) ??
                throw new InvalidOperationException($"Expected primitive compilation for {name}.");
        void Expect(PrimitiveRoutine routine, VmValue[] arguments, object value)
        {
            if (!routine.TryInvoke(arguments, out var result) || !Equals(result.ToObject(), value))
                throw new InvalidOperationException($"Unexpected primitive result for {value}.");
        }

        var scoped = Compile("Scoped");
        Expect(scoped, [VmValue.FromInteger(3), VmValue.FromBoolean(true)], 24L);
        Expect(scoped, [VmValue.FromInteger(3), VmValue.FromBoolean(false)], 3L);
        var add = Compile("Add");
        Expect(add, [VmValue.FromInteger(2), VmValue.FromInteger(3)], 5L);
        if (add.TryInvoke([VmValue.FromInteger(long.MaxValue), VmValue.FromInteger(1)], out _) ||
            add.TryInvoke([VmValue.FromBoolean(false), VmValue.FromInteger(1)], out _))
            throw new InvalidOperationException("Primitive arithmetic did not request fallback for overflow or mismatched arguments.");
        var guard = Compile("Guard");
        Expect(guard, [VmValue.FromBoolean(false), VmValue.FromInteger(0)], false);
        if (guard.TryInvoke([VmValue.FromBoolean(true), VmValue.FromInteger(0)], out _))
            throw new InvalidOperationException("Primitive division by zero did not request fallback.");
        Expect(Compile("Remainder"), [VmValue.FromInteger(long.MinValue), VmValue.FromInteger(-1)], 0L);
        Expect(Compile("LiteralRemainder"), [VmValue.FromInteger(long.MinValue)], long.MinValue % 3);
        Expect(Compile("LiteralRemainder"), [VmValue.FromInteger(19)], 1L);
        if (Compile("LiteralZeroRemainder").TryInvoke([VmValue.FromInteger(1)], out _))
            throw new InvalidOperationException("A literal zero remainder divisor must request fallback.");
        Expect(Compile("LiteralBoundary"), [VmValue.FromInteger(long.MaxValue)], long.MaxValue);
        Expect(Compile("LiteralBoundary"), [VmValue.FromInteger(5)], 7L);
        Expect(Compile("DefaultBoundary"), [VmValue.FromInteger(long.MaxValue)], long.MaxValue);
        Expect(Compile("DefaultBoundary"), [VmValue.FromInteger(5)], 6L);
        Expect(Compile("ChangedCounter"), [VmValue.FromInteger(5)], long.MaxValue);
        var boundary = Compile("Boundary");
        Expect(boundary, [VmValue.FromInteger(long.MaxValue), VmValue.FromInteger(1)], long.MaxValue);
        Expect(boundary, [VmValue.FromInteger(long.MinValue), VmValue.FromInteger(-1)], long.MinValue);
        if (boundary.TryInvoke([VmValue.FromInteger(0), VmValue.FromInteger(0)], out _))
            throw new InvalidOperationException("A zero loop step must request fallback.");

        foreach (string name in new[] { "HasSideEffects", "Calls", "Recursive" })
            if (PrimitiveRoutine.TryCompile(syntax.Routines.Single(routine => routine.Name == name)) is not null)
                throw new InvalidOperationException($"Unsupported routine {name} was compiled as a primitive leaf.");
    }

    private static void PrimitiveStorageAndPlan()
    {
        var scalar = new Cell("Integer", VmValue.FromInteger(long.MinValue));
        if (scalar.ReadVmValue().IntegerValue != long.MinValue || !Equals(scalar.Value, long.MinValue))
            throw new InvalidOperationException("Initial primitive integer storage lost Int64 min.");
        scalar.AssignVmValue(VmValue.FromInteger(long.MaxValue));
        if (!Equals(scalar.Copy().Value, long.MaxValue))
            throw new InvalidOperationException("Primitive copy lost Int64 max.");

        var nullable = new Cell("Integer?", (object?)null);
        nullable.AssignVmValue(VmValue.FromInteger(long.MinValue));
        if (!Equals(nullable.Value, long.MinValue))
            throw new InvalidOperationException("Nullable storage conflated Int64 min and Nothing.");
        nullable.AssignVmValue(default);
        if (nullable.Value is not null || nullable.ReadVmValue().Kind != VmValueKind.Reference)
            throw new InvalidOperationException("Nullable storage did not preserve Nothing.");

        var number = new Cell("Double", VmValue.FromInteger(17));
        if (number.ReadVmValue().Kind != VmValueKind.Double || number.ReadVmValue().DoubleValue != 17.0)
            throw new InvalidOperationException("Primitive storage did not widen Integer to Double.");
        number.AssignVmValue(VmValue.FromDouble(-0.0));
        if (BitConverter.DoubleToInt64Bits(number.ReadVmValue().DoubleValue) != long.MinValue)
            throw new InvalidOperationException("Primitive storage lost the sign of zero.");
        const long nanBits = unchecked((long)0x7ff8000000000001UL);
        number.AssignVmValue(VmValue.FromDouble(BitConverter.Int64BitsToDouble(nanBits)));
        if (BitConverter.DoubleToInt64Bits(number.ReadVmValue().DoubleValue) != nanBits)
            throw new InvalidOperationException("Primitive storage lost the NaN payload.");

        var syntax = Parser.Parse("""
            Dim n As Integer = 1
            While N < 4
                n = n + 1
                If n = 2 Then
                    Dim inner As Integer = n
                    Print inner
                Else
                    Print N
                End If
            End While
            """);
        TypeChecker.Check(syntax);
        var body = BytecodeCompiler.Compile(syntax).Find(BytecodeKeys.Main)!;
        var plan = BytecodeExecutionPlan.For(body);
        int nameSlot = Array.FindIndex(plan.Instructions, instruction => instruction.Code == OpCode.Declare && instruction.Text == "n");
        if (nameSlot < 0 || plan.NameSlots[nameSlot] < 0 ||
            plan.Instructions.Select((instruction, index) => (instruction, index))
                .Where(item => item.instruction is { Code: OpCode.LoadName or OpCode.AddressName, Text: not null } &&
                    item.instruction.Text.Equals("n", StringComparison.OrdinalIgnoreCase))
                .Any(item => plan.NameSlots[item.index] != plan.NameSlots[nameSlot]))
            throw new InvalidOperationException("Case-insensitive name lookups must share a runtime slot.");
        if (!plan.Instructions.Select((instruction, index) => (instruction, index)).Any(item =>
                item.instruction.Code == OpCode.EnterScope && plan.EmptyScopes[item.index]) ||
            !plan.Instructions.Select((instruction, index) => (instruction, index)).Any(item =>
                item.instruction.Code == OpCode.EnterScope && !plan.EmptyScopes[item.index]))
            throw new InvalidOperationException("Runtime plan did not distinguish empty and declaration-bearing scopes.");
    }
    private static void LegacyArtifactCompatibility()
    {
        // Compressed v1 artifact generated before runtime optimisation,
        // with a fixed virtual source name. Verify execution and canonical bytes.
        const string source = """
            Function Compute(n As Integer) As Integer
                Dim total As Integer = 0
                While n > 0
                    total = total + n
                    n = n - 1
                End While
                Return total
            End Function
            Print Compute(6)
            """;
        const string encoded =
            "H4sIAAAAAAAC/71W3W7TMBRONsI0GAKEUPnZ0GRxx4b6QymLBNIahjStwNimcQFDMq3XmSVO5ThoZeodd4gX4DGQuETilrfgFbjh" +
            "hguwW3dNl8T50TRLqWqffOd85zvHjuuNuqVrmqZXz2naIbBs6HnIA+arnQWw4foMk/7sEKxDCh3EEB1Mn/EJMAEBC2Cr20FyukoY" +
            "aiPKFzc7kADzEDS4A2CWFoDl2r7Dl0oPuNH1aXOIsVEbNrt330IP9HoiKmI+JcLpmMO62+r2I9/ex6TFTY+xs8kcxk3SEXMZtOP4" +
            "rBLMMLTxBz4zR04amGcE7ZWDjnhpG9o+EmZ2PPr7gaXYO55ZeZRZWZmZAlhV4kZkX+5hG8mcLZe0eEYuCWZTxwTSrkymgXZZ0Cic" +
            "S1OgeOOkKoE6ldTZPO9w4ZjL1QSv/WKxssKdbeD2HjtReYOEqlnkDQIramCos5Y9D7eJFHoL0jZKEHLYeeMU7o0oLKkZHAmTs5CJ" +
            "8Uu1TMUs16OKmaaBAjHLmeoVBFZyApdS7qPM9Q3nWT212ipjJ7V2oK6LJ7A/Sz0Vl1qWslXzbuy0yu8oToS0B+7gUyQbJVTItPuw" +
            "Fki1nCXVWkrGO0cELNfp+AxxCsvNJvL4p7rIiWPKfGiv9VkXVZ/mJD0ZZMhBhHljx+U6xYTFiWRBe9hey7Tth9EZW/B+SKWltJ3E" +
            "MxBsUEIRRxrGxsnU6SeAKyVemZoubclb2wrxHflXqEd3YXN4oXvqtnxbOiG+bfM3nI5LmTTna4wJfns8wx8HYmKIm+Q0/7nIH36h" +
            "1EZv/pODL2pntWPjksBMhTBiRZZDQHUtYtwSUF0ZLjz07Jj5HBihAh1cok2ZR0F4EZLNZnM1JzBGCCNW+qeOkEpulki8Mcl/zofw" +
            "IiESG1SfTCxlaBQE5kJkoEexoBvRoGGgK1GYm5ORiijJzYhGnY5XMRZoCODlvMDrGXUvCFAhEnQnvtmic1PrYURi1OwMI7bCilYy" +
            "IgUMsgtt74IR2X7ivcV4GYzsMszmaKVrasxEpHJil87k6KL5qewET+uQ+/h99d2Tnvn598HPN0z/dnXt68Mv69aPT3/9F3Ns/8+v" +
            "/z36a9FiEAAA";
        var directory = Directory.CreateTempSubdirectory("geobasic-legacy-artifact-");
        try
        {
            string legacyPath = Path.Combine(directory.FullName, "old.blc");
            using (var zipped = new MemoryStream(Convert.FromBase64String(encoded)))
            using (var gzip = new System.IO.Compression.GZipStream(zipped, System.IO.Compression.CompressionMode.Decompress))
            using (var file = File.Create(legacyPath))
                gzip.CopyTo(file);

            BasicEngine.CheckFile(legacyPath);
            using var output = new StringWriter();
            BasicEngine.RunFile(legacyPath, output);
            if (output.ToString().TrimEnd() != "21")
                throw new InvalidOperationException("Legacy v1 bytecode returned an unexpected result.");

            var syntax = Parser.Parse(source, "legacy.bas");
            TypeChecker.Check(syntax);
            string generated = Path.Combine(directory.FullName, "new.blc");
            BytecodeFile.Write(generated, new BytecodeArtifact(BytecodeArtifactKind.Program, syntax, BytecodeCompiler.Compile(syntax)));
            if (!File.ReadAllBytes(legacyPath).SequenceEqual(File.ReadAllBytes(generated)))
                throw new InvalidOperationException("Optimisation changed the canonical v1 artifact.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void PrimitiveDebuggerParity()
    {
        WithProgram("debug source statements in a primitive routine", """
            Function Compute(n As Integer) As Integer
                Dim total As Integer = 0
                While n > 0
                    Dim amount As Integer
                    amount = n
                    total = total + amount
                    n = n - 1
                End While
                Return total
            End Function
            Print Compute(2)
            """, (path, compiled) =>
        {
            using var interpretedOutput = new StringWriter();
            using var compiledOutput = new StringWriter();
            var interpretedTrace = new PrimitiveTrace();
            var compiledTrace = new PrimitiveTrace();
            BasicEngine.PrepareDebugFile(path).Run(interpretedOutput, null, interpretedTrace);
            BasicEngine.PrepareDebugFile(compiled).Run(compiledOutput, null, compiledTrace);
            if (interpretedOutput.ToString().TrimEnd() != "3" ||
                interpretedOutput.ToString() != compiledOutput.ToString() ||
                !interpretedTrace.Entries.SequenceEqual(compiledTrace.Entries) ||
                interpretedTrace.Entries.Count(entry => entry.Line == 3) != 3 ||
                !compiledTrace.Entries.Any(entry => entry.Line == 5 && entry.Variables.Contains("amount:Integer=0")))
                throw new InvalidOperationException("Primitive routine debugging lost output, statement locations or local variables.");
        });
    }

    private sealed class PrimitiveTrace : IBasicDebugger
    {
        internal List<(int Line, int Depth, string Variables)> Entries { get; } = [];

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            string variables = string.Join(",", getFrames()[0].Variables
                .Select(variable => $"{variable.Name}:{variable.Type}={variable.Value}"));
            Entries.Add((location.Line, depth, variables));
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
                    throw new InvalidOperationException($"{Path.GetExtension(input)}: expected {expected}, received {actual}.");
            }
        });
    }

    private static void VerifyError(string name, string source, string fragment, int line)
    {
        WithProgram(name, source, (path, compiled) =>
        {
            BasicException? interpreted = null;
            foreach (string input in new[] { path, compiled })
            {
                using var output = new StringWriter();
                try
                {
                    BasicEngine.RunFile(input, output);
                    throw new InvalidOperationException($"{Path.GetExtension(input)} unexpectedly completed.");
                }
                catch (BasicException error)
                {
                    if (!error.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase) ||
                        error.Span.SourceName != path || error.Span.Line != line || output.ToString().Length != 0)
                        throw new InvalidOperationException($"Unexpected {Path.GetExtension(input)} error at {error.Span}: {error.Message}");
                    if (interpreted is not null && (error.Span != interpreted.Span || error.Message != interpreted.Message))
                        throw new InvalidOperationException($"Different diagnostics for source and bytecode: {interpreted.Span}: {interpreted.Message} vs {error.Span}: {error.Message}");
                    interpreted = error;
                }
            }
        });
    }

    private static void WithProgram(string name, string source, Action<string, string> verify)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-optimized-");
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
