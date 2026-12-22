using GeoBasic.Core;

internal static class ObjectOptimizationTests
{
    public static void ExecutionParity()
    {
        NativeEngagement();
        Verify("""
            Class Counter
                Protected seed As Integer
                Public Property Value As Integer
                Public Property OptionalValue As Integer?
                Public Sub New(initial As Integer)
                    Me.seed = initial
                    Me.Value = initial * 2
                End Sub
                Public Overridable Function Score(weight As Integer) As Integer
                    Return Me.seed * weight + Me.Value
                End Function
                Public Sub Change(delta As Integer)
                    Me.Value = Me.Value + delta
                    Me.seed = Me.seed + 9223372036854775807
                End Sub
            End Class
            Class Derived Inherits Counter
                Public Sub New(initial As Integer)
                    MyBase.New(initial)
                End Sub
                Public Overrides Function Score(weight As Integer) As Integer
                    Return Me.seed * weight - Me.Value
                End Function
                Public Function BaseScore(weight As Integer) As Integer
                    Return MyBase.Score(weight)
                End Function
            End Class
            Dim a = New Derived(4)
            Dim b = New Counter(2)
            Dim parent As Counter = a
            Print parent.Score(3)
            Print a.BaseScore(3)
            Print b.Score(3)
            Print a.OptionalValue = Nothing
            a.OptionalValue = -9223372036854775808
            Print a.OptionalValue
            a.OptionalValue = Nothing
            Print a.OptionalValue = Nothing
            Try
                parent.Change(3)
            Catch problem
                Print problem.Message
                Print problem.Line
                Print problem.Column
            End Try
            Print a.Value
            Print b.Value
            Print parent.Score(3)
            """, "4\n20\n10\nTrue\n-9223372036854775808\nTrue\nInteger overflow.\n14\n27\n11\n4\n1");

        Verify("""
            Class Root
                Public Overridable Property Number As Integer
            End Class
            Class Leaf Inherits Root
                Private value As Integer
                Public Overrides Property Number As Integer
                    Get
                        Return Me.value + 10
                    End Get
                    Set
                        Me.value = Value * 2
                    End Set
                End Property
                Public Sub SetBase(n As Integer)
                    MyBase.Number = n
                End Sub
                Public Function GetBase() As Integer
                    Return MyBase.Number
                End Function
            End Class
            Dim item = New Leaf()
            Dim root As Root = item
            root.Number = 5
            item.SetBase(7)
            Print root.Number
            Print item.GetBase()
            """, "20\n7");

        Verify("""
            Class Item
                Public Overridable Function Compute(n As Integer) As Integer
                    Return n + 100
                End Function
            End Class
            Class Derived Inherits Item
                Public Overrides Function Compute(n As Integer) As Integer
                    Return n * 2
                End Function
            End Class
            Class Holder
                Public Property Current As Item
            End Class
            Function Replace(holder As Holder, replacement As Item) As Integer
                holder.Current = replacement
                Return 3
            End Function
            Function Invoke(holder As Holder, replacement As Item) As Integer
                Return holder.Current.Compute(Replace(holder, replacement))
            End Function
            Dim holder = New Holder()
            holder.Current = New Item()
            Print Invoke(holder, New Derived())
            Print Invoke(holder, New Item())
            Print Invoke(holder, New Derived())
            """, "103\n6\n103");
    }

    private static void NativeEngagement()
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return;
        var syntax = Parser.Parse("""
            Class Parent
                Protected seed As Integer
                Public Property Enabled As Boolean
                Public Sub New(initial As Integer)
                    Me.seed = initial
                    Me.Enabled = True
                End Sub
                Public Overridable Function Compute(value As Integer) As Integer
                    Return Me.seed + value
                End Function
            End Class
            Class Child Inherits Parent
                Public Sub New(initial As Integer)
                    MyBase.New(initial)
                End Sub
                Public Overrides Function Compute(value As Integer) As Integer
                    Dim adjusted As Integer = Me.seed * value
                    adjusted = adjusted + 1
                    Return adjusted
                End Function
                Public Function Toggle(flag As Boolean) As Boolean
                    Me.Enabled = Not flag
                    Return Me.Enabled
                End Function
                Public Function Fault(delta As Integer) As Integer
                    Me.seed = Me.seed + delta
                    Return Me.seed * 9223372036854775807
                End Function
                Public ReadOnly Property Custom As Integer
                    Get
                        Return Me.seed
                    End Get
                End Property
                Public Function ReadCustom() As Integer
                    Return Me.Custom
                End Function
            End Class
            """);
        TypeChecker.Check(syntax);
        var code = BytecodeCompiler.Compile(syntax);
        var parent = syntax.Classes[0];
        var child = syntax.Classes[1];
        var layout = new Interpreter.ObjectLayout([parent, child]);
        var instance = new Interpreter.ObjectInstance(layout, _ => throw new InvalidOperationException("Scalar defaults should use the precomputed layout."));
        Interpreter.NativeObjectRoutine? Compile(ClassDecl owner, string name)
        {
            var routine = owner.Members.OfType<RoutineDecl>().Single(item => item.Name == name);
            var body = code.Find(BytecodeKeys.Routine(owner, routine))!;
            return Interpreter.NativeObjectRoutine.TryCompile(body, routine, owner, layout);
        }

        var constructor = Compile(parent, "New") ?? throw new InvalidOperationException("Scalar constructor was not compiled to CLR IL.");
        var method = Compile(child, "Compute") ?? throw new InvalidOperationException("Virtual method was not compiled to CLR IL.");
        var toggle = Compile(child, "Toggle") ?? throw new InvalidOperationException("Boolean member operations were not compiled.");
        var fault = Compile(child, "Fault") ?? throw new InvalidOperationException("Faulting scalar method was not compiled.");
        if (!constructor.TryInvoke(instance, [VmValue.FromInteger(5)], out _) ||
            !method.TryInvoke(instance, [VmValue.FromInteger(3)], out var result) || result.IntegerValue != 16 ||
            !toggle.TryInvoke(instance, [VmValue.FromBoolean(true)], out var toggled) || toggled.BooleanValue)
            throw new InvalidOperationException("Native object routines did not execute their scalar fields and locals correctly.");

        try
        {
            fault.TryInvoke(instance, [VmValue.FromInteger(2)], out _);
            throw new InvalidOperationException("Native object routine should report integer overflow.");
        }
        catch (BasicException error) when (error.Message == "Integer overflow.")
        {
            if (!method.TryInvoke(instance, [VmValue.FromInteger(1)], out result) || result.IntegerValue != 8)
                throw new InvalidOperationException("An earlier field mutation was lost or repeated when a later native operation faulted.");
        }
        if (Compile(child, "ReadCustom") is not null)
            throw new InvalidOperationException("A custom getter must retain canonical method execution.");
    }

    private static void Verify(string source, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-object-layout-");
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
                if (actual != expected)
                    throw new InvalidOperationException($"{Path.GetExtension(file)} expected:\n{expected}\nactual:\n{actual}");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
