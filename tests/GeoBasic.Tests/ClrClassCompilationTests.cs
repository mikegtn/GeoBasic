using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using GeoBasic.Core;

internal static class ClrClassCompilationTests
{
    private const string Polymorphic = """
        Class AlphaCell
            Protected offset As Integer
            Public Property Value As Integer
            Public Sub New(initial As Integer)
                Me.offset = initial + 1
                Me.Value = initial * 2
            End Sub
            Public Overridable Function Adjust(delta As Integer) As Integer
                Return Me.Value + Me.offset + delta
            End Function
            Public Function Process(count As Integer) As Integer
                Dim checksum As Integer = 0
                For i As Integer = 0 To count - 1
                    If i Mod 2 = 0 Then
                        Me.Value = Me.Value + 1
                    Else
                        Me.Value = Me.Value + 3
                    End If
                    checksum = checksum + Me.Adjust(i)
                Next i
                Return checksum
            End Function
        End Class
        Class BetaCell Inherits AlphaCell
            Public Sub New(initial As Integer)
                MyBase.New(initial + 2)
                Me.Value = Me.Value + 1
            End Sub
            Public Overrides Function Adjust(delta As Integer) As Integer
                Return MyBase.Adjust(delta) * 2
            End Function
        End Class
        Function Measure(seed As Integer) As Integer
            Dim cells = New AlphaCell[3]
            cells[0] = New AlphaCell(seed)
            cells[1] = New BetaCell(seed + 1)
            cells[2] = cells[0]
            Dim total As Integer = 0
            For i As Integer = 0 To cells.Length - 1
                total = total + cells[i].Process(i + 2)
            Next i
            Return total + cells[0].Value + cells[1].Value
        End Function
        Print Measure(2)
        Print Measure(4)
        """;

    private const string PrimitiveFields = """
        Class Gauge
            Private active As Boolean
            Public Property Amount As Double
            Public Sub New(enabled As Boolean, initial As Double)
                Me.active = enabled
                Me.Amount = initial
            End Sub
            Public Function Difference(delta As Integer) As Double
                If Me.active Then
                    Me.Amount = Me.Amount + delta
                Else
                    Me.Amount = Me.Amount - delta
                End If
                Return Me.Amount / 2
            End Function
        End Class
        Function Measure(input As Integer) As Double
            Dim first = New Gauge(True, input)
            Dim second = New Gauge(False, input)
            Return first.Difference(5) + first.Difference(-3) + second.Difference(2)
        End Function
        Print Measure(4)
        """;

    private const string CapturedReferences = """
        Class SlotCell
            Public Property Value As Integer
            Public Sub New(initial As Integer)
                Me.Value = initial
            End Sub
        End Class
        Class Shelf
            Public Property Items As SlotCell[]
            Public Sub New()
                Me.Items = New SlotCell[1]
                Me.Items[0] = New SlotCell(10)
            End Sub
            Public Function GetFirst() As SlotCell
                Return Me.Items[0]
            End Function
            Public Sub SetFirst(item As SlotCell)
                Me.Items[0] = item
            End Sub
            Public Function ReplaceFirst() As Integer
                Me.SetFirst(New SlotCell(99))
                Return 11
            End Function
            Public Function Capture() As Integer
                Dim previous = Me.GetFirst()
                Me.Items[0].Value = Me.ReplaceFirst()
                Return previous.Value * 100 + Me.Items[0].Value
            End Function
        End Class
        Function Work() As Integer
            Dim holder = New Shelf()
            Dim capture = holder.Capture()
            Dim cells = New SlotCell[2]
            cells[0] = New SlotCell(2)
            cells[1] = New SlotCell(3)
            Dim previous = cells[1]
            Dim total As Integer = 0
            For Each item In cells
                total = total + item.Value
                If item.Value = 2 Then
                    cells[1].Value = 7
                    cells[1] = New SlotCell(100)
                End If
            Next item
            Return capture * 100000 + total * 1000 + cells[1].Value * 10 + previous.Value
        End Function
        Print Work()
        """;

    private const string Faults = """
        Class FaultCell
            Public Property Value As Integer
            Public Sub New(initial As Integer)
                Me.Value = initial
            End Sub
            Public Function Explode() As Integer
                Return Me.Value + 9223372036854775807
            End Function
            Public Function Take(input As Integer) As Integer
                Return input
            End Function
        End Class
        Function CallMissing() As Integer
            Dim absent As FaultCell
            Dim item = New FaultCell(1)
            Return absent.Take(item.Explode())
        End Function
        Function StoreMissing() As Integer
            Dim absent As FaultCell
            Dim item = New FaultCell(1)
            absent.Value = item.Explode()
            Return 0
        End Function
        Function StoreOutside() As Integer
            Dim cells = New FaultCell[1]
            Dim item = New FaultCell(1)
            cells[1] = New FaultCell(item.Explode())
            Return 0
        End Function
        Function IndexMissing() As Integer
            Dim cells As FaultCell[]
            Dim item = New FaultCell(1)
            Return cells[item.Explode()].Value
        End Function
        Function Overflow() As Integer
            Dim item = New FaultCell(1)
            Return item.Explode()
        End Function
        Try
            Print CallMissing()
        Catch error
            Print error.Message
            Print error.Line
            Print error.Column
        End Try
        Try
            Print StoreMissing()
        Catch error
            Print error.Message
            Print error.Line
            Print error.Column
        End Try
        Try
            Print StoreOutside()
        Catch error
            Print error.Message
            Print error.Line
            Print error.Column
        End Try
        Try
            Print IndexMissing()
        Catch error
            Print error.Message
            Print error.Line
            Print error.Column
        End Try
        Try
            Print Overflow()
        Catch error
            Print error.Message
            Print error.Line
            Print error.Column
        End Try
        """;

    private const string Escapes = """
        Class Container
            Public Property Value As Integer
        End Class
        Function Create() As Container
            Dim item = New Container()
            item.Value = 13
            Return item
        End Function
        Function Increment(item As Container) As Integer
            item.Value = item.Value + 1
            Return item.Value
        End Function
        Function Inspect(items As Container[]) As Integer
            Return items[0].Value
        End Function
        Function Closed() As Integer
            Dim item = New Container()
            item.Value = 5
            Return item.Value
        End Function
        Dim item = Create()
        Print Increment(item)
        Dim cells = New Container[1]
        cells[0] = item
        Print Inspect(cells)
        Print item.Value
        Print Closed()
        """;

    private const string ObservableEffects = """
        Class Printer
            Public Function Publish() As Integer
                Print 81
                Return 9
            End Function
        End Class
        Class Signal
            Public Property Value As Integer
            Public Function Sender() As Integer
                Return 7
            End Function
            Public Sub Receiver(value As Integer)
                Me.Value = value
            End Sub
            Public Sub Dispatch()
                Wait(Me.Sender() As Integer, Me.Receiver)
            End Sub
        End Class
        Class Computed
            Private stored As Integer
            Public Property Value As Integer
                Get
                    Return Me.stored + 1
                End Get
                Set
                    Me.stored = Value
                End Set
            End Property
        End Class
        Function Logged() As Integer
            Dim item = New Printer()
            Return item.Publish()
        End Function
        Function Awaited() As Integer
            Dim item = New Signal()
            item.Dispatch()
            Return item.Value
        End Function
        Function Accessed() As Integer
            Dim item = New Computed()
            item.Value = 4
            Return item.Value
        End Function
        Print Logged()
        Print Awaited()
        Print Accessed()
        """;

    private const string Recursion = """
        Class Walker
            Public Function Descend(n As Integer) As Integer
                If n = 0 Then
                    Return 0
                End If
                Return 1 + Me.Descend(n - 1)
            End Function
        End Class
        Function Start(n As Integer) As Integer
            Dim item = New Walker()
            Return item.Descend(n)
        End Function
        Print Start(254)
        Try
            Print Start(255)
        Catch error
            Print error.Message
            Print error.Line
            Print error.Column
        End Try
        Print Start(2)
        """;

    private const string DepthAdmission = """
        Class DeepCell
            Public Function Inner() As Integer
                Return 42
            End Function
            Public Function Outer() As Integer
                Return Me.Inner()
            End Function
        End Class
        Function Direct() As Integer
            Dim item = New DeepCell()
            Return item.Outer()
        End Function
        Function Nest(n As Integer) As Integer
            If n = 0 Then
                Return Direct()
            End If
            Return Nest(n - 1)
        End Function
        Print Nest(252)
        Try
            Print Nest(253)
        Catch error
            Print error.Message
            Print error.Line
            Print error.Column
        End Try
        Print Direct()
        """;

    internal static void ExecutionParity()
    {
        Verify(Polymorphic, "248\n328");
        Verify(PrimitiveFields, "8.5");
        Verify(CapturedReferences, "119910007");
        Verify(Faults, FaultOutput);
        Verify(NonNullFacts, NonNullOutput);
        Verify(Escapes, "14\n14\n14\n5");
        Verify(ObservableEffects, "81\n9\n7\n5");
        Verify(Recursion, "254\nRoutine nesting limit of 256 exceeded.\n6\n23\n2");
        Verify(DepthAdmission, "42\nRoutine nesting limit of 256 exceeded.\n6\n19\n42");
        LegacyArtifact();

        if (!RuntimeFeature.IsDynamicCodeSupported || !RuntimeFeature.IsDynamicCodeCompiled)
            return;

        ClassEngagement();
        PrimitiveEngagement();
        ReferenceCaptureEngagement();
        FaultEngagement();
        NonNullFactEngagement();
        RejectedGraphs();
    }

    private const string FaultOutput = "Cannot access a member of Nothing.\n16\n12\n" +
        "Cannot access a member of Nothing.\n21\n5\n" +
        "Array index 1 is out of bounds for length 1.\n27\n10\n" +
        "Cannot index Nothing.\n33\n12\nInteger overflow.\n7\n25";

    private const string NonNullFacts = """
        Class ProofCell
            Public Property Value As Integer
            Public Function Read() As Integer
                Return Me.Value
            End Function
            Public Function Take(flag As Boolean, input As Integer) As Integer
                Return input
            End Function
        End Class
        Function Straight() As Integer
            Dim item = New ProofCell()
            Dim alias = item
            alias.Value = 4
            Return item.Read() + alias.Read()
        End Function
        Function Rebound() As Integer
            Dim item = New ProofCell()
            Dim initial = item.Read()
            item = Nothing
            Return item.Take(True, 1 \ 0)
        End Function
        Function Conditional(flag As Boolean) As Integer
            Dim item As ProofCell
            Dim anchor = New ProofCell()
            If flag Then
                Dim initial = item.Read()
            End If
            Return item.Take(True, 1 \ 0)
        End Function
        Function ShortCircuit() As Integer
            Dim item As ProofCell
            Dim anchor = New ProofCell()
            Return anchor.Take(False And item.Read() = 1, item.Take(True, 1 \ 0))
        End Function
        Function LoopRebound() As Integer
            Dim item = New ProofCell()
            For i As Integer = 1 To 2
                Dim initial = item.Read()
                item = Nothing
            Next i
            Return 1
        End Function
        Print Straight()
        Try
            Print Rebound()
        Catch problem
            Print problem.Message
            Print problem.Line
        End Try
        Try
            Print Conditional(False)
        Catch problem
            Print problem.Message
            Print problem.Line
        End Try
        Try
            Print ShortCircuit()
        Catch problem
            Print problem.Message
            Print problem.Line
        End Try
        Try
            Print LoopRebound()
        Catch problem
            Print problem.Message
            Print problem.Line
        End Try
        """;

    private const string NonNullOutput = "8\nCannot access a member of Nothing.\n20\n" +
        "Cannot access a member of Nothing.\n28\nCannot access a member of Nothing.\n33\n" +
        "Cannot access a member of Nothing.\n38";

    private static ProgramSyntax Check(string source)
    {
        var syntax = Parser.Parse(source, "direct-clr-classes.bas");
        TypeChecker.Check(syntax);
        return syntax;
    }

    private static ClrClassRoutine? Compile(ProgramSyntax syntax, string routine) =>
        ClrClassCompiler.TryCompile(syntax.Routines.Single(item => item.Name == routine),
            syntax.Classes.ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase));

    private static void ClassEngagement()
    {
        var syntax = Check(Polymorphic);
        var plan = Compile(syntax, "Measure") ??
            throw new InvalidOperationException("A confined polymorphic object routine did not compile to real CLR types.");
        var parent = plan.GeneratedTypes["AlphaCell"];
        var child = plan.GeneratedTypes["BetaCell"];
        Require(parent.Assembly.IsCollectible && ReferenceEquals(child.BaseType, parent),
            "The generated CLR types must be collectible and retain actual inheritance.");
        const BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        Require(parent.GetField("Value", members)?.FieldType == typeof(long) &&
            parent.GetField("offset", members)?.FieldType == typeof(long),
            "The generated object did not contain physical Int64 fields.");
        var adjust = child.GetMethod("Adjust", members) ?? throw new InvalidOperationException("Missing generated override.");
        Require(adjust.IsVirtual && adjust.GetBaseDefinition().DeclaringType == parent,
            "GeoBasic's overrides must be genuine CLR virtual overrides.");
        var leaf = parent.GetMethod("Adjust", members) ?? throw new InvalidOperationException("Missing generated leaf method.");
        Require((leaf.MethodImplementationFlags & MethodImplAttributes.AggressiveInlining) != 0,
            "The simple generated leaf method lacks the CLR inlining hint.");
        Require(child.GetConstructors(members).Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(long))),
            "Expected a typed CLR constructor for the derived class.");
        Require(plan.MaximumNestedDepth >= 2, "Base constructors and method calls require nested invocation depth.");
        Require(plan.TryInvoke([VmValue.FromInteger(2)], out var first) && first.IntegerValue == 248 &&
            plan.TryInvoke([VmValue.FromInteger(4)], out var second) && second.IntegerValue == 328,
            "Direct native execution lost field or reference identity across calls.");

        // Ensure the generated class route also runs through compiled execution,
        // rather than only when directly invoked by the test.
        var code = BytecodeCompiler.Compile(syntax);
        using var output = new StringWriter();
        var execution = new Interpreter.Execution(syntax, output, TextReader.Null);
        execution.AddBytecode(code);
        execution.Run();
        var targets = (IDictionary)typeof(Interpreter.Execution)
            .GetField("routineCallTargets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(execution)!;
        var target = targets[syntax.Routines.Single(item => item.Name == "Measure")]!;
        Require(target.GetType().GetField("directClass", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target)
            is ClrClassRoutine, "Compiled execution did not retain the direct CLR-class plan.");
        Require(output.ToString().ReplaceLineEndings("\n").TrimEnd('\n') == "248\n328",
            "The integrated direct CLR class route returned incorrect results.");
    }

    private static void PrimitiveEngagement()
    {
        var plan = Compile(Check(PrimitiveFields), "Measure") ??
            throw new InvalidOperationException("Primitive Boolean and Double fields did not compile.");
        const BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var type = plan.GeneratedTypes["Gauge"];
        Require(type.GetField("active", members)?.FieldType == typeof(bool) &&
            type.GetField("Amount", members)?.FieldType == typeof(double), "Expected native Boolean and Double fields.");
        Require(plan.TryInvoke([VmValue.FromInteger(4)], out var value) && value.Kind == VmValueKind.Double && value.DoubleValue == 8.5,
            "Direct class execution changed numeric widening or Boolean branching.");
    }

    private static void ReferenceCaptureEngagement()
    {
        var plan = Compile(Check(CapturedReferences), "Work") ??
            throw new InvalidOperationException("The closed object-array iteration did not compile to CLR classes.");
        Require(plan.TryInvoke([], out var result) && result.IntegerValue == 119910007,
            "Direct CLR member capture or For Each reference snapshots changed semantics.");
    }

    private static void FaultEngagement()
    {
        var syntax = Check(Faults);
        ExpectFault("CallMissing", "Cannot access a member of Nothing.", 16, 12);
        ExpectFault("StoreMissing", "Cannot access a member of Nothing.", 21, 5);
        ExpectFault("StoreOutside", "Array index 1 is out of bounds for length 1.", 27, 10);
        ExpectFault("IndexMissing", "Cannot index Nothing.", 33, 12);
        ExpectFault("Overflow", "Integer overflow.", 7, 25);

        void ExpectFault(string routine, string message, int line, int column)
        {
            var plan = Compile(syntax, routine) ?? throw new InvalidOperationException($"{routine} did not enter the CLR class backend.");
            try
            {
                plan.TryInvoke([], out _);
                throw new InvalidOperationException($"Expected a language fault from {routine}.");
            }
            catch (BasicException error)
            {
                Require(error.Message == message && error.Span.Line == line && error.Span.Column == column &&
                    error.Span.SourceName == "direct-clr-classes.bas",
                    $"{routine} faulted at {error.Span}: {error.Message}, expected {line}:{column}: {message}");
            }
        }
    }

    private static void NonNullFactEngagement()
    {
        var syntax = Check(NonNullFacts);
        var straight = Compile(syntax, "Straight") ??
            throw new InvalidOperationException("Fresh-reference aliases did not enter the CLR class backend.");
        Require(straight.TryInvoke([], out var result) && result.IntegerValue == 8,
            "An alias changed after a proven nonnull receiver access.");

        ExpectNullFault("Rebound", 20);
        ExpectNullFault("Conditional", 28, VmValue.FromBoolean(false));
        ExpectNullFault("ShortCircuit", 33);
        ExpectNullFault("LoopRebound", 38);

        void ExpectNullFault(string routine, int line, params VmValue[] arguments)
        {
            var plan = Compile(syntax, routine) ??
                throw new InvalidOperationException($"{routine} did not enter the CLR class backend.");
            try
            {
                plan.TryInvoke(arguments, out _);
                throw new InvalidOperationException($"Expected a null receiver fault from {routine}.");
            }
            catch (BasicException error)
            {
                Require(error.Message == "Cannot access a member of Nothing." && error.Span.Line == line,
                    $"{routine} changed the receiver fault order: {error.Span}: {error.Message}");
            }
        }
    }

    private static void RejectedGraphs()
    {
        var escapes = Check(Escapes);
        Require(Compile(escapes, "Create") is null && Compile(escapes, "Increment") is null && Compile(escapes, "Inspect") is null,
            "A class reference or array crossing the native entry boundary was admitted.");
        Require(Compile(escapes, "Closed") is not null, "An independent confined graph should remain eligible.");
        var effects = Check(ObservableEffects);
        Require(Compile(effects, "Logged") is null && Compile(effects, "Awaited") is null && Compile(effects, "Accessed") is null,
            "A graph with observable host effects, asynchronous effects or unsupported accessors was admitted.");
        Require(Compile(Check(Recursion), "Start") is null, "Unbounded recursive method dispatch was admitted.");
        var direct = Compile(Check(DepthAdmission), "Direct") ??
            throw new InvalidOperationException("The nonrecursive routine should be eligible even when its caller is recursive.");
        Require(direct.MaximumNestedDepth >= 2, "The CLR class compiler underestimated nonrecursive nested method depth.");
    }

    private static void LegacyArtifact()
    {
        // Version-one artifact compiled by the preceding complex-object runtime.
        // Only its virtual source name and matching container digest were normalized.
        const string source = """
            Class Vessel
                Public Property Value As Integer
                Public Sub New(initial As Integer)
                    Me.Value = initial
                End Sub
                Public Function Increment(delta As Integer) As Integer
                    Me.Value = Me.Value + delta
                    Return Me.Value
                End Function
            End Class
            Function LegacyWork() As Integer
                Dim item = New Vessel(3)
                Return item.Increment(4)
            End Function
            Print LegacyWork()
            """;
        const string encoded =
            "H4sIAAAAAAAC/8VYO28TQRC2SbATSAQhESlCIFpRgYliO09XxEmEIpwQxTyESIrNeeOccg9rby/BROEP0FFQISgoaGgpkfgNdBSI" +
            "gpaGXwA7d3s+v+7s8x1w0vpxe/PtfDPfzqydL+RX4rFYLP79Qix2glYUbBjEQLknJ2gTqwTl0EPC7ygohTaIukeoPXf9UNZKfHKL" +
            "6hVCWXWVSPDI/WqFCLN1jZEyofzmurFNcOmeplRRbh8rBkmhO4QxPpfTTEVJoWLDN2dZrJiEWy9LEncA5WZS6KFMmYmVu9bS/Hux" +
            "gjWUO0EFWeMWmRRa0RVT5bfS/HNRN6nkOKOQMpaqtySF8mExnN7DBjo9TblUtnWTcSDBZAtTbsocvgJH1mQmY0+mjQ5lXYcyM906" +
            "tJtC24SZVIMFnJDk9VK1IezLhiGXtSJTGbiCaZkwWNeZtjO19rQCTm0TichHEF/3AfBCTAuHNkiL/7Ou/0tdx7M5fZ6QAXIkwHz9" +
            "dzPjuWL3SYgiErs11zbJcRAdZ/+BjktEYbg7Fc+77mTTPaq4Dvz/SHkheikvRCTlvKxhWhUMCmT/77IPsge6pZ/Jdo95j3cLzHTO" +
            "Ae2YMzOZPPCSywfMn5SjV08fupemH5GlCECWetmy1l4Re6BFIdGIYLFOr/MRiaAes+fYLYYqruuaRIlKNBakxM73snd34SSzvGcw" +
            "iiVWO8nksUHcKmq3a6h2dB9L1jlqt3nxdN3iQeqpXdbtMt5Q1QMU21VZFSpz2iYjakMfcBhY3VR+1iQ0cix0tkzLJkS98TRY4HAU" +
            "K+KZmpBZs19H9ky2RQvpukNcZiFAdOoaWe286g0dZAN4o8xFvtNXsKJEGeDZVv+zPQYYXCNhy5JQm7dLQTppmwLgA7zQc8YjR5kL" +
            "XuUK1iOPdHoYpMyleyw1RYYZaRXfFpU1FlC6bZXTKowGfk0k5lwSvYc/apBgJ2FJpyURjTXNVMXH5jaxoZdMpbEMqxWdssi6SD//" +
            "nQ9DxbIG7xf5T/5Yko/LfLS3Osdn3OT85les3XUVkOK+SL/F1dbesg1hPxXS/hIf1G6wOZcukI8P8ZeJrpH7mpFHwf6ir32Cz9hN" +
            "C1Di7fybBJSzviiQUKivnhwTw/xlKBzGCGCM+GIM8plaTfYEig8HCmt/S8I6O+LYtw3o1HDHgPoL9nxIwYa0B+r8AHigl3K2dKb5" +
            "2QyElIBQDfoCn+EzG8QTeri/o04gcFYH8AQ5CyBjviBQeMS/Np4wFzqz8U9TX0cu/mkKaT/ekqba1gDURDJ0spIRJMtyYyyMG4NJ" +
            "QTaUZgDkWkcQ678A74gDyKQvCGy7m96SS4aTXGKgY8HvFExAGA0ZzKmBkDsnEXLnhLT/Vfz46vPjK30PdsZ/vLz9/sO3txPvvnx9" +
            "PTv++dOLn8/f3PgDwoyGirgYAAA=";

        var directory = Directory.CreateTempSubdirectory("geobasic-legacy-clr-classes-");
        try
        {
            string legacyPath = Path.Combine(directory.FullName, "previous.blc");
            using (var zipped = new MemoryStream(Convert.FromBase64String(encoded)))
            using (var gzip = new System.IO.Compression.GZipStream(zipped, System.IO.Compression.CompressionMode.Decompress))
            using (var file = File.Create(legacyPath))
                gzip.CopyTo(file);
            BasicEngine.CheckFile(legacyPath);
            using var output = new StringWriter();
            BasicEngine.RunFile(legacyPath, output);
            Require(output.ToString().Trim() == "7", "The preceding runtime's object artifact executed incorrectly.");

            var syntax = Parser.Parse(source, "legacy-clr-classes.bas");
            TypeChecker.Check(syntax);
            string current = Path.Combine(directory.FullName, "current.blc");
            BytecodeFile.Write(current, new BytecodeArtifact(BytecodeArtifactKind.Program, syntax, BytecodeCompiler.Compile(syntax)));
            Require(File.ReadAllBytes(legacyPath).SequenceEqual(File.ReadAllBytes(current)),
                "CLR type compilation changed the canonical version-one bytecode artifact.");

            if (RuntimeFeature.IsDynamicCodeSupported && RuntimeFeature.IsDynamicCodeCompiled)
            {
                var artifact = BytecodeFile.Read(legacyPath);
                TypeChecker.Check(artifact.Syntax);
                var plan = Compile(artifact.Syntax, "LegacyWork") ??
                    throw new InvalidOperationException("Previous object bytecode metadata was not eligible for direct CLR class compilation.");
                Require(plan.TryInvoke([], out var result) && result.IntegerValue == 7,
                    "Direct execution of previous object bytecode metadata returned the wrong result.");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Verify(string source, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-real-clr-classes-");
        try
        {
            string path = Path.Combine(directory.FullName, "main.bas");
            string compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            foreach (string file in new[] { path, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(file, output);
                string actual = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n');
                Require(actual == expected, $"{Path.GetExtension(file)} expected:\n{expected}\nactual:\n{actual}");
            }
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
