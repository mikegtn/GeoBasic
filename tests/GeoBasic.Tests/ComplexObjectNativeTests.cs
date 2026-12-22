using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using GeoBasic.Core;

internal static class ComplexObjectNativeTests
{
    private const string PolymorphicLoops = """
        Class Counter
            Public Property Value As Integer
            Public Sub New(initial As Integer)
                Me.Value = 0
                For i As Integer = 1 To initial
                    Me.Value = Me.Value + 1
                Next i
            End Sub
            Public Overridable Function Advance(count As Integer) As Integer
                Dim i As Integer = 1
                While i <= count
                    If i Mod 2 = 0 Then
                        Me.Value = Me.Value + 2
                    Else
                        Me.Value = Me.Value + 1
                    End If
                    i = i + 1
                End While
                Return Me.Value
            End Function
        End Class
        Class Derived Inherits Counter
            Public Sub New(initial As Integer)
                MyBase.New(initial)
                For i As Integer = 0 To 1
                    Me.Value = Me.Value + 1
                Next i
            End Sub
            Public Overrides Function Advance(count As Integer) As Integer
                Dim before = MyBase.Advance(count)
                Dim j As Integer = 0
                While j < 2
                    Me.Value = Me.Value + 3
                    j = j + 1
                End While
                Return before + Me.Value
            End Function
        End Class
        Function Work() As Integer
            Dim items = New Counter[4]
            For i As Integer = 0 To items.Length - 1
                If i Mod 2 = 0 Then
                    items[i] = New Counter(i + 1)
                Else
                    items[i] = New Derived(i + 1)
                End If
            Next i
            Dim alias = items
            Dim total As Integer = 0
            For pass As Integer = 0 To 2
                For i As Integer = 0 To items.Length - 1
                    Dim item = alias[i]
                    total = total + item.Advance(i + 1)
                    item.Value = item.Value + pass
                Next i
            Next pass
            Return total + items[0].Value + alias[3].Value
        End Function
        Print Work()
        """;

    private const string TopLevelFor = """
        Class Counter
            Public Property Value As Integer
            Public Function Increment(delta As Integer) As Integer
                Me.Value = Me.Value + delta
                Return Me.Value
            End Function
        End Class
        Dim items = New Counter[3]
        For j As Integer = 0 To 2
            items[j] = New Counter()
            items[j].Value = j + 1
        Next j
        Dim i As Integer = 0
        Dim total As Integer = 0
        For i = 0 To items.Length - 1
            total = total + items[i].Increment(i + 1)
        Next i
        Print total
        Print i
        Print items[2].Value
        """;

    private const string ForEachSnapshot = """
        Class Counter
            Public Property Value As Integer
        End Class
        Function Work(items As Counter[]) As Integer
            Dim total As Integer = 0
            Dim count As Integer = 0
            Dim alias = items
            For Each item In items
                total = total + item.Value
                If count = 0 Then
                    alias[1].Value = 20
                    alias[1] = New Counter()
                    alias[1].Value = 200
                End If
                item.Value = item.Value + 10
                count = count + 1
            Next item
            Return total
        End Function
        Function Missing(items As Counter[]) As Integer
            For Each item In items
                Return item.Value
            Next item
            Return -1
        End Function
        Dim items = New Counter[3]
        For i As Integer = 0 To 2
            items[i] = New Counter()
            items[i].Value = i + 1
        Next i
        Dim second = items[1]
        Print Work(items)
        Print items[0].Value
        Print second.Value
        Print items[1].Value
        Print items[2].Value
        Dim absent As Counter[]
        Try
            Print Missing(absent)
        Catch problem
            Print problem.Message
            Print problem.Line
            Print problem.Column
        End Try
        Dim after As Integer = 0
        For Each item In items
            after = after + item.Value
        Next item
        Print after
        """;

    private const string ObjectCasts = """
        Interface IValue
            Property Value As Integer
        End Interface
        Class Parent
            Public Property Value As Integer
        End Class
        Class Child Inherits Parent Implements IValue
        End Class
        Class Other Inherits Parent
        End Class
        Function Work(item As Parent, other As Parent) As Integer
            Dim alias = Cast(item, IValue)
            alias.Value = alias.Value + 7
            Dim result = TryCast(other, IValue)
            If result = Nothing Then
                Return item.Value
            End If
            Return result.Value
        End Function
        Function Bad(item As Parent) As Integer
            Dim wrong = Cast(item, IValue)
            Return wrong.Value
        End Function
        Dim child = New Child()
        child.Value = 5
        Dim second = New Other()
        Print Work(child, second)
        Print child.Value
        Try
            Print Bad(second)
        Catch problem
            Print problem.Message
            Print problem.Line
            Print problem.Column
        End Try
        """;

    public static void ExecutionParity()
    {
        Verify(PolymorphicLoops, "376");
        Verify(TopLevelFor, "12\n3\n6");
        Verify(ForEachSnapshot, "24\n11\n30\n200\n13\nCannot iterate Nothing.\n21\n5\n224");
        Verify(ObjectCasts, "12\n12\nCannot cast 'Other' to 'IValue'.\n21\n17");
        InterfaceDispatch();
        FaultsAndPartialEffects();
        ReceiverAndAddressEvaluation();
        CustomAccessors();
        LiteralFieldPaths();
        AsyncFallback();
        NativeEngagement();
    }

    private static void LiteralFieldPaths()
    {
        const string source = """
            Interface IStored
                Property Value As Integer
            End Interface
            Class First Implements IStored
                Public Property Marker As Integer
                Public Property Value As Integer
            End Class
            Class Second Implements IStored
                Public Property Value As Integer
                Public Property Marker As Integer
            End Class
            Class Base
                Public Overridable Property Value As Integer
            End Class
            Class Derived Inherits Base
                Public Overrides Property Value As Integer
                Public Sub WriteBoth(n As Integer)
                    Me.Value = n
                    MyBase.Value = n + 1
                End Sub
                Public Function ReadBase() As Integer
                    Return MyBase.Value
                End Function
            End Class
            Function StoreAll(items As IStored[]) As Integer
                Dim total As Integer = 0
                For i As Integer = 0 To items.Length - 1
                    items[i].Value = i + 5
                    total = total + items[i].Value
                Next i
                Return total
            End Function
            Function StoreBase(item As Base, n As Integer) As Integer
                item.Value = n
                Return item.Value
            End Function
            Dim a = New First()
            Dim b = New Second()
            a.Marker = 100
            b.Marker = 200
            Dim items = New IStored[2]
            items[0] = a
            items[1] = b
            Print StoreAll(items)
            Print a.Value
            Print b.Value
            Print a.Marker
            Print b.Marker
            Dim child = New Derived()
            child.WriteBoth(12)
            Print child.Value
            Print child.ReadBase()
            Print StoreBase(child, 15)
            Print child.Value
            Print child.ReadBase()
            """;
        Verify(source, "11\n5\n6\n100\n200\n12\n13\n15\n15\n13");

        var syntax = Parser.Parse(source);
        TypeChecker.Check(syntax);
        using var output = new StringWriter();
        var execution = new Interpreter.Execution(syntax, output, TextReader.Null);
        Require(execution.ResolveLiteralFieldSlot("IStored", "Value", false, null) is null,
            "An interface field with inconsistent storage slots must retain dynamic dispatch.");
        Require(execution.ResolveLiteralFieldSlot("Base", "Value", false, null) is null,
            "An overridden auto-property can occupy a distinct storage slot.");
        Require(execution.ResolveLiteralFieldSlot("Derived", "Value", false, "Derived") == 1,
            "The derived auto-property must resolve to its own stored index.");
        Require(execution.ResolveLiteralFieldSlot("Base", "Value", true, "Derived") == 0,
            "MyBase must resolve to the base auto-property's stored index.");
    }

    private static void InterfaceDispatch() => Verify("""
        Interface ICounter
            Property Value As Integer
            Function Advance(count As Integer) As Integer
        End Interface
        Class Counter Implements ICounter
            Public Property Value As Integer
            Public Overridable Function Advance(count As Integer) As Integer
                For i As Integer = 1 To count
                    Me.Value = Me.Value + 1
                Next i
                Return Me.Value
            End Function
        End Class
        Class Doubler Inherits Counter
            Public Overrides Function Advance(count As Integer) As Integer
                Return MyBase.Advance(count * 2)
            End Function
        End Class
        Function Work(items As ICounter[]) As Integer
            Dim total As Integer = 0
            For pass As Integer = 1 To 2
                For i As Integer = 0 To items.Length - 1
                    Dim item = items[i]
                    If item <> Nothing Then
                        total = total + item.Advance(pass)
                        item.Value = item.Value + 1
                    End If
                Next i
            Next pass
            Return total
        End Function
        Dim first = New Counter()
        Dim last = New Doubler()
        Dim items = New ICounter[4]
        items[0] = first
        items[2] = first
        items[3] = last
        Print Work(items)
        Print first.Value
        Print last.Value
        Print items[1] = Nothing
        """, "28\n10\n8\nTrue");

    private static void FaultsAndPartialEffects() => Verify("""
        Class Counter
            Public Property Value As Integer
            Public Sub Increment()
                Me.Value = Me.Value + 1
            End Sub
            Public Function Explode() As Integer
                Me.Value = Me.Value + 1
                Return Me.Value * 9223372036854775807
            End Function
            Public Function FaultAfterLoop() As Integer
                For i As Integer = 1 To 2
                    Me.Increment()
                Next i
                Return Me.Explode()
            End Function
        End Class
        Function Run(items As Counter[]) As Integer
            Dim i As Integer = 0
            While i < items.Length
                items[i].Increment()
                If i = 1 Then
                    Return items[i].FaultAfterLoop()
                End If
                i = i + 1
            End While
            Return -1
        End Function
        Dim items = New Counter[2]
        items[0] = New Counter()
        items[1] = New Counter()
        Try
            Print Run(items)
        Catch problem
            Print problem.Message
            Print problem.Line
            Print problem.Column
        End Try
        Print items[0].Value
        Print items[1].Value
        """, "Integer overflow.\n8\n25\n1\n4");

    private static void ReceiverAndAddressEvaluation() => Verify("""
        Class Counter
            Public Property Value As Integer
            Public Function Read(offset As Integer) As Integer
                Return Me.Value + offset
            End Function
        End Class
        Class Holder
            Public Property Current As Counter
            Public Function Replace() As Integer
                Me.Current = New Counter()
                Me.Current.Value = 100
                Return 7
            End Function
        End Class
        Function CaptureMethod(holder As Holder) As Integer
            Return holder.Current.Read(holder.Replace())
        End Function
        Function CaptureAssignment(holder As Holder) As Integer
            holder.Current.Value = holder.Replace()
            Return holder.Current.Value
        End Function
        Function NullReceiver(holder As Holder) As Integer
            Return holder.Current.Read(1 \ 0)
        End Function
        Function NullAssignment(holder As Holder) As Integer
            holder.Current.Value = 1 \ 0
            Return 0
        End Function
        Function NullArray(items As Counter[]) As Integer
            Return items[1 \ 0].Value
        End Function
        Function IndexFailure(items As Counter[]) As Integer
            items[1] = New Counter()
            Return 0
        End Function
        Dim holder = New Holder()
        holder.Current = New Counter()
        holder.Current.Value = 20
        Dim first = holder.Current
        Print CaptureMethod(holder)
        Print first.Value
        Print holder.Current.Value
        Dim second = holder.Current
        Print CaptureAssignment(holder)
        Print second.Value
        holder.Current = Nothing
        Dim absent As Counter[]
        Dim present = New Counter[1]
        Try
            Print NullReceiver(holder)
        Catch problem
            Print problem.Message
            Print problem.Line
            Print problem.Column
        End Try
        Try
            Print NullAssignment(holder)
        Catch problem
            Print problem.Message
            Print problem.Line
            Print problem.Column
        End Try
        Try
            Print NullArray(absent)
        Catch problem
            Print problem.Message
            Print problem.Line
            Print problem.Column
        End Try
        Try
            Print IndexFailure(present)
        Catch problem
            Print problem.Message
            Print problem.Line
            Print problem.Column
        End Try
        Print present[0] = Nothing
        """, "27\n20\n100\n100\n7\nCannot access a member of Nothing.\n23\n19\nCannot access a member of Nothing.\n26\n12\nCannot index Nothing.\n30\n12\nArray index 1 is out of bounds for length 1.\n33\n10\nTrue");

    private static void CustomAccessors() => Verify("""
        Class Counter
            Public Overridable Property Value As Integer
            Public Property Reads As Integer
            Public Property Writes As Integer
        End Class
        Class Custom Inherits Counter
            Private underlying As Integer
            Public Overrides Property Value As Integer
                Get
                    Me.Reads = Me.Reads + 1
                    Return Me.underlying + 10
                End Get
                Set
                    Me.Writes = Me.Writes + 1
                    Me.underlying = Value
                End Set
            End Property
            Public Function ReadBase() As Integer
                Return MyBase.Value
            End Function
        End Class
        Function Work(items As Counter[]) As Integer
            Dim total As Integer = 0
            For i As Integer = 0 To items.Length - 1
                Dim item = items[i]
                item.Value = item.Value + 1
                total = total + item.Value
            Next i
            Return total
        End Function
        Dim plain = New Counter()
        Dim c = New Custom()
        Dim items = New Counter[3]
        items[0] = plain
        items[1] = c
        items[2] = c
        Print Work(items)
        Print c.Reads
        Print c.Writes
        Print c.ReadBase()
        Print plain.Value
        """, "54\n4\n2\n0\n1");

    private static void AsyncFallback() => Verify("""
        Class Gate
            Public Property Data As Integer[]
            Public Function Worker() As Integer
                While Me.Data[0] = 0
                End While
                Return 7
            End Function
            Public Sub Complete(value As Integer)
                Me.Data[1] = value
            End Sub
            Public Sub Start()
                Me.Data[2] = Me.Data[2] + 1
                Async(Me.Worker() As Integer, Me.Complete)
            End Sub
        End Class
        Function Work(gate As Gate) As Integer
            Dim i As Integer = 0
            While gate.Data[1] = 0 And i < 1000000
                If i = 0 Then
                    gate.Start()
                    gate.Data[0] = 1
                End If
                i = i + 1
            End While
            Return gate.Data[1]
        End Function
        Dim gate = New Gate()
        gate.Data = New Integer[3]
        Print Work(gate)
        Print gate.Data[2]
        """, "7\n1");

    private static void NativeEngagement()
    {
        if (!RuntimeFeature.IsDynamicCodeSupported || !RuntimeFeature.IsDynamicCodeCompiled)
            return;

        // Passing an object array from the surrounding VM deliberately exercises
        // the compatible NativeBlock path: these references cannot be replaced
        // by the isolated direct CLR class representation.
        var fallbackSource = PolymorphicLoops.ReplaceLineEndings("\n")
            .Replace("Function Work() As Integer\n    Dim items = New Counter[4]", "Function Work(items As Counter[]) As Integer")
            .Replace("Print Work()", "Print Work(New Counter[4])");
        var syntax = Parser.Parse(fallbackSource);
        TypeChecker.Check(syntax);
        var program = BytecodeCompiler.Compile(syntax);
        using var output = new StringWriter();
        var execution = new Interpreter.Execution(syntax, output, TextReader.Null);
        execution.AddBytecode(program);
        execution.Run();
        Require(output.ToString().Trim() == "376", "Complex native engagement program returned an incorrect result.");

        // Check the per-execution caches after actual compiled execution. A
        // region abandoned after failed native invocation clears its block.
        var routineTargets = (IDictionary)GetField(execution, "routineCallTargets")!;
        var work = syntax.Routines.Single(routine => routine.Name == "Work");
        Require(routineTargets[work] is { } target && GetField(target, "complex") is not null,
            "The surrounding object-array loops were not compiled to CLR IL.");

        var objectTargets = (IDictionary)GetField(execution, "objectRoutineTargets")!;
        var derived = syntax.Classes.Single(type => type.Name == "Derived");
        var advance = derived.Members.OfType<RoutineDecl>().Single(routine => routine.Name == "Advance");
        bool complexMethod = objectTargets.Values.Cast<IDictionary>().Any(methods =>
            methods[advance] is { } method && GetField(method, "complex") is not null);
        Require(complexMethod, "The complex overriding method was not compiled to CLR IL.");

        var main = Parser.Parse(TopLevelFor);
        TypeChecker.Check(main);
        var mainCode = BytecodeCompiler.Compile(main);
        Require(NativeLoopCatalog.Get(mainCode.Find(BytecodeKeys.Main)!).Any(region => region.Syntax is ForStmt),
            "Verified top-level For loops were not catalogued for native compilation.");
        using var mainOutput = new StringWriter();
        var mainExecution = new Interpreter.Execution(main, mainOutput, TextReader.Null);
        mainExecution.AddBytecode(mainCode);
        mainExecution.Run();
        Require(mainOutput.ToString().ReplaceLineEndings("\n").TrimEnd('\n') == "12\n3\n6",
            "Top-level native For loop returned an incorrect result.");
        var nativeLoops = (IDictionary)GetField(mainExecution, "nativeLoopBlocks")!;
        Require(nativeLoops.Values.Cast<object?>().Count(block => block is not null) >= 2,
            "The object-array top-level For regions were not compiled to CLR IL.");

        var snapshot = Parser.Parse(ForEachSnapshot);
        TypeChecker.Check(snapshot);
        using var snapshotOutput = new StringWriter();
        var snapshotExecution = new Interpreter.Execution(snapshot, snapshotOutput, TextReader.Null);
        var snapshotCode = BytecodeCompiler.Compile(snapshot);
        var eachRegion = NativeLoopCatalog.Get(snapshotCode.Find(BytecodeKeys.Main)!).Single(region => region.Syntax is ForEachStmt);
        snapshotExecution.AddBytecode(snapshotCode);
        snapshotExecution.Run();
        Require(snapshotOutput.ToString().ReplaceLineEndings("\n").TrimEnd('\n') ==
            "24\n11\n30\n200\n13\nCannot iterate Nothing.\n21\n5\n224",
            "The native object For Each loop failed to preserve reference snapshot semantics and fault location.");
        var snapshotTargets = (IDictionary)GetField(snapshotExecution, "routineCallTargets")!;
        var snapshotWork = snapshot.Routines.Single(routine => routine.Name == "Work");
        Require(snapshotTargets[snapshotWork] is { } snapshotTarget && GetField(snapshotTarget, "complex") is not null,
            "The routine containing the object-array For Each loop was not compiled to CLR IL.");
        var snapshotMissing = snapshot.Routines.Single(routine => routine.Name == "Missing");
        Require(snapshotTargets[snapshotMissing] is { } missingTarget && GetField(missingTarget, "complex") is not null,
            "The faulting object-array For Each loop was not compiled to CLR IL.");
        var snapshotLoops = (IDictionary)GetField(snapshotExecution, "nativeLoopBlocks")!;
        Require(snapshotLoops[eachRegion] is not null,
            "The top-level object-array For Each loop was not compiled to CLR IL.");

        var casts = Parser.Parse(ObjectCasts);
        TypeChecker.Check(casts);
        using var castOutput = new StringWriter();
        var castExecution = new Interpreter.Execution(casts, castOutput, TextReader.Null);
        castExecution.AddBytecode(BytecodeCompiler.Compile(casts));
        castExecution.Run();
        Require(castOutput.ToString().ReplaceLineEndings("\n").TrimEnd('\n') ==
            "12\n12\nCannot cast 'Other' to 'IValue'.\n21\n17", "Native object casts changed the diagnostic or reference identity.");
        var castTargets = (IDictionary)GetField(castExecution, "routineCallTargets")!;
        var castWork = casts.Routines.Single(routine => routine.Name == "Work");
        Require(castTargets[castWork] is { } castTarget && GetField(castTarget, "complex") is not null,
            "The object cast and interface-member routine was not compiled to CLR IL.");
        var badCast = casts.Routines.Single(routine => routine.Name == "Bad");
        Require(castTargets[badCast] is { } badCastTarget && GetField(badCastTarget, "complex") is not null,
            "The faulting object-cast routine was not compiled to CLR IL.");
    }

    private static object? GetField(object target, string name) => target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(target);

    private static void Verify(string source, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-complex-object-native-");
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
