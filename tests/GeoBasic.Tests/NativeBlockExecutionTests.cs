using System.Collections;
using System.Reflection;
using GeoBasic.Core;

internal static class NativeBlockExecutionTests
{
    public static void ExecutionParity()
    {
        NativeEngagement();
        CancellableNativeEngagement();
        LegacyLoopArtifact();
        VerifyProgram("literal loop step preserves writable counters and remainder faults", """
            Dim n As Integer = 0
            Dim value As Integer = -9223372036854775808
            Dim result As Integer = 0
            For n = 5 To 5 Step 2
                result = value Mod 3
            Next n
            Print result
            Print n
            For n = 9223372036854775807 To 9223372036854775807
            Next n
            Print n
            For n = 0 To 0 Step 2
                n = 9223372036854775807
            Next n
            Print n
            For n = -9223372036854775808 To -9223372036854775808 Step -1
                result = value Mod -1
            Next n
            Print n
            Print result
            Try
                For n = 1 To 2 Step 1
                    result = value Mod 0
                Next n
            Catch problem
                Print problem.Message
                Print problem.Line
                Print n
            End Try
            """, "-2\n7\n9223372036854775807\n9223372036854775807\n-9223372036854775808\n0\nDivision by zero.\n23\n1");
        VerifyProgram("main loop and native routine calls", """
            Function Twice(value As Integer) As Integer
                Return value * 2
            End Function
            Function MakeTotal(count As Integer) As Integer
                Dim numbers = New Integer[count]
                Dim total As Integer = 0
                Dim index As Integer = 0
                While index < count
                    numbers[index] = Twice(index)
                    total = total + numbers[index]
                    index = index + 1
                End While
                Return total
            End Function
            Dim index As Integer = 0
            Dim running As Integer = 10
            Dim numbers = New Integer[3]
            Dim alias = numbers
            While index < numbers.Length
                Dim fresh As Integer
                fresh = fresh + 1
                If index = 1 Then
                    Dim running As Integer = running + 50
                    numbers[index] = running + fresh
                Else
                    numbers[index] = Twice(index) + fresh
                End If
                running = running + alias[index]
                index = index + 1
            End While
            Print index
            Print running
            Print alias[0]
            Print alias[1]
            Print alias[2]
            Print MakeTotal(5)
            """, "3\n78\n1\n62\n5\n20");

        VerifyProgram("native nested multi-argument calls keep separate argument storage", """
            Function Combine(a As Integer, b As Integer) As Integer
                Return a * 100 + b
            End Function
            Function Nested(n As Integer) As Integer
                Return Combine(Combine(n, 2), Combine(3, n))
            End Function
            Print Nested(1)
            Print Nested(5)
            Print Nested(9)
            """, "10501\n50505\n90509");

        VerifyProgram("native arrays keep reference and parameter semantics", """
            Function Touch(values As Integer[], n As Integer) As Integer
                values[0] = n
                values = New Integer[2]
                values[0] = n + 1
                n = n + 10
                Return values[0] + n
            End Function
            Function SumAndFill(values As Double[], count As Integer) As Double
                Dim total As Double = 0
                Dim i As Integer = 0
                While i < count
                    values[i] = i
                    total = total + values[i] * 0.5
                    i = i + 1
                End While
                Return total
            End Function
            Dim n As Integer = 5
            Dim values = New Integer[1]
            Dim alias = values
            Print Touch(values, n)
            Print n
            Print values.Length
            Print alias[0]
            Dim real = New Double[4]
            Print SumAndFill(real, 4)
            Print real[3]
            """, "21\n5\n1\n5\n3\n3");

        VerifyProgram("partial writes after bounds failure", """
            Dim i As Integer = 0
            Dim total As Integer = 0
            Dim numbers = New Integer[3]
            Dim alias = numbers
            Try
                While i < 4
                    total = total + i
                    numbers[i] = total + 10
                    i = i + 1
                End While
            Catch problem
                Print problem.Message
                Print problem.Line
                Print i
                Print total
                Print alias[0]
                Print alias[1]
                Print alias[2]
            End Try
            """, "Array index 3 is out of bounds for length 3.\n8\n3\n6\n10\n11\n13");

        VerifyProgram("partial writes after integer overflow", """
            Dim count As Integer = 0
            Dim tally As Integer = 9223372036854775805
            Dim numbers = New Integer[3]
            Dim alias = numbers
            Try
                While count < 3
                    numbers[count] = tally
                    count = count + 1
                    tally = tally + 1
                End While
            Catch problem
                Print problem.Message
                Print problem.Line
                Print count
                Print tally
                Print alias[0]
                Print alias[1]
                Print alias[2]
            End Try
            """, "Integer overflow.\n9\n3\n9223372036854775807\n9223372036854775805\n9223372036854775806\n9223372036854775807");

        VerifyProgram("nested routine failure with live array writes", """
            Function Product(value As Integer) As Integer
                Return value * 2
            End Function
            Function Outer(values As Integer[], n As Integer) As Integer
                Dim total As Integer = 0
                While total < 1
                    values[0] = values[0] + 17
                    total = Product(n)
                End While
                Return total
            End Function
            Dim values = New Integer[1]
            Try
                Print Outer(values, 9223372036854775807)
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
                Print values[0]
            End Try
            """, "Integer overflow.\n2\n18\n17");

        VerifyProgram("Nothing and bounds checks precede index and value faults", """
            Dim absent As Integer[]
            Dim present = New Integer[1]
            Dim i As Integer = 0
            Try
                While i = 0
                    absent[1 \ 0] = 99
                    i = i + 1
                End While
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
            End Try
            Try
                While i = 0
                    present[2] = 1 \ 0
                    i = i + 1
                End While
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
            End Try
            Print i
            """, "Cannot index Nothing.\n6\n9\nArray index 2 is out of bounds for length 1.\n16\n16\n0");

        VerifyProgram("native eligible loop dispatches pending callbacks", """
            Class Gate
                Public Property Data As Integer[]
                Public Function Work() As Integer
                    While Me.Data[0] = 0
                    End While
                    Return 42
                End Function
                Public Sub Complete(result As Integer)
                    Me.Data[1] = result
                End Sub
            End Class
            Function Increment(value As Integer) As Integer
                Return value + 1
            End Function
            Function Slow(values As Integer[]) As Integer
                While values[1] = 0
                    values[0] = values[0] + 1
                End While
                Return values[0]
            End Function
            Sub Done(value As Integer)
                Print "unexpected"
            End Sub
            Dim data = New Integer[2]
            Dim gate = New Gate()
            gate.Data = data
            Async(gate.Work() As Integer, gate.Complete)
            Dim spins As Integer = 0
            While data[1] = 0 And spins < 1000000
                data[0] = 1
                spins = Increment(spins)
            End While
            Print data[1]
            Print spins < 1000000
            Dim waitData = New Integer[2]
            Try
                Wait(Slow(waitData) As Integer, Done, Seconds(0.1))
            Catch problem
                Print problem.Message
            End Try
            Dim pauseUntil = UtcNow() + Seconds(0.05)
            While UtcNow() < pauseUntil
            End While
            Dim observed = waitData[0]
            pauseUntil = UtcNow() + Seconds(0.05)
            While UtcNow() < pauseUntil
            End While
            Print waitData[0] = observed
            waitData[1] = 1
            """, "42\nTrue\nWait timed out.\nTrue");

        DebuggerParity();
    }

    private static void CancellableNativeEngagement()
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ||
            !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return;

        var syntax = Parser.Parse("""
            Class Cursor
                Public Position As Integer
                Public Function CurrentPosition() As Integer
                    Return Me.Position
                End Function
            End Class
            Function ReadWords(sourceText As String, cursor As Cursor, words As String[]) As Integer
                Dim start = cursor.Position
                Dim count = 0
                While start <= Len(sourceText) And count < words.Length
                    Dim endAt = InStrAny(sourceText, " ", start)
                    If endAt = 0 Then
                        endAt = Len(sourceText) + 1
                    End If
                    words[count] = Mid(sourceText, start, endAt - start)
                    count = count + 1
                    start = endAt + 1
                End While
                cursor.Position = start
                Return count
            End Function
            Function PositionThroughMethod(cursor As Cursor) As Integer
                Return cursor.CurrentPosition()
            End Function
            Dim cursor = New Cursor()
            cursor.Position = 1
            Dim words = New String[2]
            Print ReadWords("ab cd ef", cursor, words)
            Print words[0]
            Print words[1]
            Print PositionThroughMethod(cursor)
            """);
        TypeChecker.Check(syntax);
        using var cancellation = new CancellationTokenSource();
        using var output = new StringWriter();
        var execution = WithWorkerCancellation(syntax, output, cancellation.Token);
        execution.AddBytecode(BytecodeCompiler.Compile(syntax));
        execution.Run();
        var targets = (IDictionary)PrivateField(execution, "routineCallTargets")!;
        var reader = targets[syntax.Routines.Single(routine => routine.Name == "ReadWords")];
        var dynamicRead = targets[syntax.Routines.Single(routine => routine.Name == "PositionThroughMethod")];
        if (reader is null || PrivateField(reader, "complex") is null ||
            dynamicRead is null || PrivateField(dynamicRead, "complex") is not null ||
            output.ToString().ReplaceLineEndings("\n").TrimEnd('\n') != "2\nab\ncd\n7")
            throw new InvalidOperationException("Expected cancellable native string and field access, and VM fallback for dynamic dispatch.");

        CheckNativeCancellationCheckpoints();
    }

    private static void CheckNativeCancellationCheckpoints()
    {
        var syntax = Parser.Parse("""
            Function Count(values As Integer[]) As Integer
                values[0] = 1
                While values[1] = 0
                    values[0] = values[0] + 1
                End While
                Return values[0]
            End Function
            """);
        TypeChecker.Check(syntax);
        var routine = syntax.Routines.Single();
        var block = NativeBlock.TryCompileRoutine(routine, _ => null, checkCancellation: true) ??
            throw new InvalidOperationException("Expected a native routine with cancellation checkpoints.");
        var values = BasicArray.CreatePrimitiveDefaultArray("Integer", 2, syntax.Span);
        using var cancellation = new CancellationTokenSource();
        var execution = WithWorkerCancellation(syntax, TextWriter.Null, cancellation.Token);
        var context = new NativeBlockContext([new Cell("Integer[]", values)], [], block.Locations, execution);
        var worker = Task.Run(ObservesCancellation);
        try
        {
            // Observe a write made inside the loop before cancelling, regardless of worker start time.
            if (!SpinWait.SpinUntil(() => values.ReadIntegerAt(0) > 1, TimeSpan.FromSeconds(5)))
                throw new InvalidOperationException("The cancellable native loop did not start.");
            cancellation.Cancel();
            if (!worker.Wait(TimeSpan.FromSeconds(5)) || !worker.Result)
                throw new InvalidOperationException("The running native loop did not observe cancellation.");
        }
        finally
        {
            values.WriteIntegerAt(1, 1);
        }

        // The entry checkpoint must precede even the writes ahead of the first loop test.
        values.WriteIntegerAt(0, 0);
        if (!ObservesCancellation() || values.ReadIntegerAt(0) != 0)
            throw new InvalidOperationException("A cancelled native invocation wrote to an argument before checking cancellation.");

        bool ObservesCancellation()
        {
            try { block.TryInvoke(context, out _); }
            catch (OperationCanceledException error) when (error.CancellationToken == cancellation.Token) { return true; }
            return false;
        }
    }

    private static Interpreter.Execution WithWorkerCancellation(ProgramSyntax syntax, TextWriter output, CancellationToken cancellation)
    {
        var execution = new Interpreter.Execution(syntax, output, TextReader.Null);
        typeof(Interpreter.Execution).GetField("workerCancellation", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(execution, cancellation);
        return execution;
    }

    private static object? PrivateField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

    private static void NativeEngagement()
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ||
            !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return;

        var syntax = Parser.Parse("""
            Function Twice(value As Integer) As Integer
                Return value * 2
            End Function
            Dim i As Integer = 0
            Dim total As Integer = 0
            Dim data = New Integer[3]
            Dim alias = data
            While i < data.Length
                data[i] = Twice(i)
                total = total + alias[i]
                i = i + 1
            End While
            """);
        TypeChecker.Check(syntax);
        var loop = syntax.Statements.OfType<WhileStmt>().Single();
        var leaf = PrimitiveRoutine.TryCompile(syntax.Routines.Single()) ??
            throw new InvalidOperationException("Expected primitive call target.");
        var outerTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["i"] = "Integer", ["total"] = "Integer", ["data"] = "Integer[]", ["alias"] = "Integer[]"
        };
        NativeCallSignature? Resolve(string name) => name.Equals("Twice", StringComparison.OrdinalIgnoreCase)
            ? new NativeCallSignature("Twice", ["Integer"], "Integer") : null;
        var block = NativeBlock.TryCompileLoop(loop, name => outerTypes.GetValueOrDefault(name), Resolve) ??
            throw new InvalidOperationException("Expected a native loop for scalar and aliased primitive array work.");
        var data = BasicArray.FromValues("Integer", new object?[] { 0L, 0L, 0L }, loop.Span);
        var cells = new Dictionary<string, Cell>(StringComparer.OrdinalIgnoreCase)
        {
            ["i"] = new Cell("Integer", VmValue.FromInteger(0)),
            ["total"] = new Cell("Integer", VmValue.FromInteger(0)),
            ["data"] = new Cell("Integer[]", data),
            ["alias"] = new Cell("Integer[]", data)
        };
        var context = new NativeBlockContext(block.Bindings.Select(binding => cells[binding.Name]).ToArray(),
            block.Calls.Select(call => new NativeCallSite(leaf, _ => throw new InvalidOperationException("Unexpected fallback in eligible leaf."))).ToArray(),
            block.Locations);
        if (!block.TryInvoke(context, out _) || !context.Entered ||
            !Equals(cells["i"].Value, 3L) || !Equals(cells["total"].Value, 6L) ||
            !data.Values.SequenceEqual(new object?[] { 0L, 2L, 4L }) || !ReferenceEquals(cells["alias"].Value, data))
            throw new InvalidOperationException("Native loop failed to execute with live scalar and array storage.");

        var nestedSyntax = Parser.Parse("""
            Function Combine(a As Integer, b As Integer) As Integer
                Return a * 100 + b
            End Function
            Function Nested(n As Integer) As Integer
                Return Combine(Combine(n, 2), Combine(3, n))
            End Function
            """);
        TypeChecker.Check(nestedSyntax);
        var combinedLeaf = PrimitiveRoutine.TryCompile(nestedSyntax.Routines[0]) ??
            throw new InvalidOperationException("Expected multi-argument native leaf.");
        var nested = NativeBlock.TryCompileRoutine(nestedSyntax.Routines[1], name =>
            name.Equals("Combine", StringComparison.OrdinalIgnoreCase)
                ? new NativeCallSignature("Combine", ["Integer", "Integer"], "Integer") : null) ??
            throw new InvalidOperationException("Expected native nested calls.");
        var nestedParameter = new Cell("Integer", VmValue.FromInteger(1));
        var nestedContext = new NativeBlockContext([nestedParameter], nested.Calls.Select(_ =>
            new NativeCallSite(combinedLeaf, _ => throw new InvalidOperationException("Unexpected nested fallback."))).ToArray(),
            nested.Locations);
        foreach (long input in new long[] { 1, 5, 9 })
        {
            nestedParameter.AssignVmValue(VmValue.FromInteger(input));
            if (!nested.TryInvoke(nestedContext, out var nestedResult) || !nestedContext.Entered ||
                nestedResult.IntegerValue != input * 10001 + 500)
                throw new InvalidOperationException("Native call argument buffers corrupted a nested invocation.");
        }

        var faultSyntax = Parser.Parse("""
            Dim i As Integer = 0
            Dim data = New Integer[2]
            While i < 3
                data[i] = i + 1
                i = i + 1
            End While
            """);
        TypeChecker.Check(faultSyntax);
        var faultLoop = faultSyntax.Statements.OfType<WhileStmt>().Single();
        var faultBlock = NativeBlock.TryCompileLoop(faultLoop, name => outerTypes.GetValueOrDefault(name), _ => null) ??
            throw new InvalidOperationException("Expected native loop for faulting array writes.");
        var shortArray = new BasicArray("Integer", 2, _ => 0L, faultLoop.Span, useVmStorage: true);
        cells["data"] = new Cell("Integer[]", shortArray);
        cells["i"] = new Cell("Integer", VmValue.FromInteger(0));
        var faultContext = new NativeBlockContext(faultBlock.Bindings.Select(binding => cells[binding.Name]).ToArray(),
            [], faultBlock.Locations);
        try
        {
            faultBlock.TryInvoke(faultContext, out _);
            throw new InvalidOperationException("Native array bounds failure was lost.");
        }
        catch (BasicException error)
        {
            if (!faultContext.Entered || error.Message != "Array index 2 is out of bounds for length 2." ||
                error.Span != ((AssignStmt)faultLoop.Body[0]).Target.Span ||
                !Equals(cells["i"].Value, 2L) || !shortArray.Values.SequenceEqual(new object?[] { 1L, 2L }))
                throw new InvalidOperationException("Faulting native loop did not preserve the live partial writes and exact diagnostic.");
        }

        var routineSyntax = Parser.Parse("""
            Function SumAndFill(values As Double[], count As Integer) As Double
                Dim total As Double = 0
                Dim i As Integer = 0
                While i < count
                    values[i] = i
                    total = total + values[i] * 0.5
                    i = i + 1
                End While
                Return total
            End Function
            Function Flip(values As Boolean[]) As Boolean
                For i As Integer = 0 To values.Length - 1
                    values[i] = Not values[i]
                Next i
                Return values[0] And Not values[1]
            End Function
            Function Unsupported(value As Integer) As Integer
                Print value
                Return value
            End Function
            """);
        TypeChecker.Check(routineSyntax);
        var routine = NativeBlock.TryCompileRoutine(routineSyntax.Routines[0], _ => null) ??
            throw new InvalidOperationException("Expected native Double and primitive array routine.");
        var real = new BasicArray("Double", 4, _ => 0.0, routineSyntax.Span, useVmStorage: true);
        var parameters = new Dictionary<string, Cell>(StringComparer.OrdinalIgnoreCase)
        {
            ["values"] = new Cell("Double[]", real),
            ["count"] = new Cell("Integer", VmValue.FromInteger(4))
        };
        var routineContext = new NativeBlockContext(routine.Bindings.Select(binding => parameters[binding.Name]).ToArray(), [], routine.Locations);
        if (!routine.TryInvoke(routineContext, out var result) || !routineContext.Entered ||
            result.Kind != VmValueKind.Double || result.DoubleValue != 3.0 ||
            !real.Values.SequenceEqual(new object?[] { 0.0, 1.0, 2.0, 3.0 }))
            throw new InvalidOperationException("Native routine lost Double widening or primitive array mutation.");
        var flip = NativeBlock.TryCompileRoutine(routineSyntax.Routines[1], _ => null) ??
            throw new InvalidOperationException("Expected native Boolean array and For routine.");
        var flags = new BasicArray("Boolean", 2, _ => false, routineSyntax.Span, useVmStorage: true);
        flags.ElementAt(1, routineSyntax.Span).AssignVmValue(VmValue.FromBoolean(true));
        var flagCells = new Cell[] { new Cell("Boolean[]", flags) };
        var flagContext = new NativeBlockContext(flagCells, [], flip.Locations);
        if (!flip.TryInvoke(flagContext, out result) || !flagContext.Entered ||
            result.Kind != VmValueKind.Boolean || !result.BooleanValue ||
            !flags.Values.SequenceEqual(new object?[] { true, false }))
            throw new InvalidOperationException("Native routine lost Boolean array values or For iteration semantics.");
        if (NativeBlock.TryCompileRoutine(routineSyntax.Routines[2], _ => null) is not null)
            throw new InvalidOperationException("Unsupported Print routine was compiled natively.");
    }
    private static void LegacyLoopArtifact()
    {
        // Version-one fixture produced before native blocks, retaining canonical
        // instructions and a fixed virtual source name.
        const string source = """
            Dim i As Integer = 0
            Dim data = New Integer[2]
            While i < data.Length
                data[i] = i + 3
                i = i + 1
            End While
            Print data[0] + data[1]
            """;
        const string encoded =
            "H4sIAAAAAAAC/71XTW/TMBhut2VhX4zBYNP4EIoQFwpq0oVqFZe17DCpK9BNcIAhea3XWSROlTpjZRonLiAuSPwOEGeOiF/AldOO" +
            "cOIXgN0lLFkbN3EKlRIldp7343kfv7WL5WIpnUql0q+nUql9pWSAVgu2lMLjzYxStRyCsPe2TgCBJsSEve8r154hXFcKyl1krhOT" +
            "KBmlAkxIBxB93Gg3ofu6iglsQJsOrmJEEDDQC/pWODZQRgTawFjZa7KPHgLDgWyaUBMB+O7RTPaAhtIEmH1TptEpBTWjlCzDMemQ" +
            "lqWTlmPXPO8GbIBa+yYGBO3CW1ugpRzw8GoUOCf3OiAgkD52DCM08wp8vmzboO2mvmJ06N04mXgZ4gbZSUCZ1pWy5qNsUYAyH17V" +
            "EuLjUf5oBxnQJb1k4Tol1sJ+booIA9ujtAy3SYBx6sOd8qk1GFvuOLZ8pNTuNWkxiEVLqzxxstlciZqsosZOwPMaNLeg7fquwhqk" +
            "Fmx+aK6YQqNTI1HnWXNVxLN3W6CSPvxSJHjRqrcDDWS51UIN7JZ0A9gNGCBuFdfhXnLeFo/j1CPF2fEbVzs+L6pIK1qMy+bftT8w" +
            "+ftT0EX0rxV76T9my8rxqFGXklGr5pPh9Xgtq4/AoxRFj6vewetCjyvNfyEL9YATlpoTKKseu58mqswmr//Gk9V9G2HiqipeuQfU" +
            "UvNx/yi7WmrirV8+4T4kH7v6kVQ9eILV/8OwymNIS8iwpiaskJ4QH2190oJZdt099Kxgx3QfGVn2Nqh556E1q+4YwW2+2bRs4h2X" +
            "kpwx2IlshF4mQPg6O52xgVl6zdCrC/Db/aV6/S53TndhUDaBZHpzpdDTRHqI3uajeB86CZ1lI5NhUJ/j8PiHePEzktjaCYVLw/Qm" +
            "c9MPxY4y7ISw6zEGPxMGH6WDR3vyUANzzMAYL/Y7odgFLtar2UIv6MVhHuNcsUmMFEmYsXEuvL/ncbE6nx6JwlW422kxt2mGPRfF" +
            "7XCXMkZcWKjbG6Fup8VJnpR4UH62ktRPzBymGHYqSsjpLqYk3hruw5QkzNQl8TU0Hwkq9eRY5jW7/suPC+cGnZZ5fZ4LnZB5FeKv" +
            "Ppm3DKLlOyOe7wUhRXbyPS/kdU7u123CxXxFFlZkKi0MvSoOffX2y9f3bw6/fX53eOrDg08/KmamffZj4eWoZlZ//nr6/Q/Mu6ep" +
            "uhYAAA==";
        var directory = Directory.CreateTempSubdirectory("geobasic-legacy-native-loop-");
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
            if (output.ToString().TrimEnd() != "7")
                throw new InvalidOperationException("Existing v1 loop artifact executed incorrectly.");

            var syntax = Parser.Parse(source, "legacy-native.bas");
            TypeChecker.Check(syntax);
            string generated = Path.Combine(directory.FullName, "new.blc");
            BytecodeFile.Write(generated, new BytecodeArtifact(BytecodeArtifactKind.Program, syntax, BytecodeCompiler.Compile(syntax)));
            if (!File.ReadAllBytes(legacyPath).SequenceEqual(File.ReadAllBytes(generated)))
                throw new InvalidOperationException("Native loop compilation changed the canonical v1 artifact.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void DebuggerParity()
    {
        WithProgram("native eligible main loop under debugger", """
            Dim i As Integer = 0
            Dim data = New Integer[2]
            While i < data.Length
                Dim fresh As Integer
                data[i] = fresh + i
                i = i + 1
            End While
            Print data[1]
            """, (path, compiled) =>
        {
            using var sourceOutput = new StringWriter();
            using var compiledOutput = new StringWriter();
            var sourceTrace = new Trace();
            var compiledTrace = new Trace();
            BasicEngine.PrepareDebugFile(path).Run(sourceOutput, null, sourceTrace);
            BasicEngine.PrepareDebugFile(compiled).Run(compiledOutput, null, compiledTrace);
            if (sourceOutput.ToString().TrimEnd() != "1" ||
                sourceOutput.ToString() != compiledOutput.ToString() ||
                !sourceTrace.Entries.SequenceEqual(compiledTrace.Entries) ||
                sourceTrace.Entries.Count(entry => entry.Line == 3) != 3 ||
                !compiledTrace.Entries.Any(entry => entry.Line == 5 && entry.Values.Contains("fresh:Integer=0")))
                throw new InvalidOperationException("Native-eligible loop debugging did not preserve statement stops, locals and output.");
        });
    }

    private sealed class Trace : IBasicDebugger
    {
        internal List<(int Line, int Depth, string Values)> Entries { get; } = [];
        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            string values = string.Join(",", getFrames()[0].Variables
                .Select(variable => $"{variable.Name}:{variable.Type}={variable.Value}"));
            Entries.Add((location.Line, depth, values));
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
        var directory = Directory.CreateTempSubdirectory("geobasic-native-block-");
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
