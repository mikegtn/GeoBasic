using BasicLang.Core;

internal static class ModuleTests
{
    public static void MultiFileTypes()
    {
        WithDirectory(directory =>
        {
            Write(directory, "lib/Contracts.bas", """
                Module Contracts
                    Interface INamed
                        ReadOnly Property Name As String
                    End Interface
                    Type Details
                        Seats As Integer
                    End Type
                    Enum Status
                        Scheduled
                        Delayed
                    End Enum
                End Module
                """);
            Write(directory, "lib/Vehicles.bas", """
                Module Vehicles
                    Import Contracts
                    Abstract Class Vehicle Implements Contracts.INamed
                        Protected label As String
                        Public ReadOnly Property Name As String
                            Get
                                Return Me.label
                            End Get
                        End Property
                        Public Abstract Function Seats() As Integer
                    End Class
                    Class Train Inherits Vehicle
                        Private info As Contracts.Details
                        Public Sub New(name As String)
                            Me.label = name
                            Me.info.Seats = 216
                        End Sub
                        Public Overrides Function Seats() As Integer
                            Return Me.info.Seats
                        End Function
                    End Class
                    Function Make(name As String) As Vehicle
                        Return New Train(name)
                    End Function
                End Module
                """);
            var main = Write(directory, "main.bas", """
                Import "lib/Vehicles.bas"
                Import "lib/Contracts.bas"
                Dim vehicle As Vehicles.Vehicle = Vehicles.Make("Three-car unit")
                Dim named As Contracts.INamed = vehicle
                Dim fleet = New Contracts.INamed[1]
                fleet[0] = named
                Print fleet[0].Name
                Print Cast(vehicle, Vehicles.Train).Seats()
                Print Contracts.Status.Delayed
                """);
            BasicEngine.CheckFile(main);
            using var output = new StringWriter();
            BasicEngine.RunFile(main, output);
            ExpectOutput(output, "Three-car unit\n216\nContracts.Status.Delayed");
        });
    }

    public static void NamespacesAndBuiltins()
    {
        WithDirectory(directory =>
        {
            Write(directory, "Alpha.bas", """
                Module Alpha
                    Class Item
                        Public Property Value As Integer
                    End Class
                    Enum Status
                        Ready = 11
                    End Enum
                    Function Value() As Integer
                        Dim item = New Item()
                        item.Value = ToInt(Status.Ready)
                        Return item.Value
                    End Function
                    Function Size() As Integer
                        Return Len("abc")
                    End Function
                End Module
                """);
            Write(directory, "Beta.bas", """
                Module Beta
                    Class Item
                    End Class
                    Function Value() As Integer
                        Return 22
                    End Function
                    Function Len(value As String) As Integer
                        Return 7
                    End Function
                    Function Size() As Integer
                        Return Len("abc")
                    End Function
                End Module
                """);
            var main = Write(directory, "main.bas", """
                Import alpha
                Import Beta
                Function Value() As Integer
                    Return 33
                End Function
                Function Len(value As String) As Integer
                    Return 99
                End Function
                Class Item
                    Public Property Value As Integer
                End Class
                Print Alpha.Value()
                Print Beta.Value()
                Print Value()
                Print Alpha.Size()
                Print Beta.Size()
                Print Len("abc")
                Dim alpha As Item
                alpha = New Item()
                alpha.Value = 42
                Print alpha.Value
                """);
            using var output = new StringWriter();
            BasicEngine.RunFile(main, output);
            ExpectOutput(output, "11\n22\n33\n3\n7\n99\n42");
        });
    }

    public static void DiamondImports()
    {
        WithDirectory(directory =>
        {
            Write(directory, "Shared.bas", """
                Module Shared
                    Class Item
                        Public Property Value As Integer
                    End Class
                End Module
                """);
            Write(directory, "Left.bas", """
                Module LeftModule
                    Import Shared
                    Function Make() As Shared.Item
                        Dim item = New Shared.Item()
                        item.Value = 8
                        Return item
                    End Function
                End Module
                """);
            Write(directory, "Right.bas", """
                Module RightModule
                    Import "./Shared.bas"
                    Function Read(item As Shared.Item) As Integer
                        Return item.Value
                    End Function
                End Module
                """);
            var main = Write(directory, "main.bas", """
                Import "Left.bas"
                Import "Right.bas"
                Import Shared
                Import "./Shared.bas"
                Dim item As Shared.Item = LeftModule.Make()
                Print RightModule.Read(item)
                """);
            using var output = new StringWriter();
            BasicEngine.RunFile(main, output);
            ExpectOutput(output, "8");
        });
    }

    public static void DirectImportsAndIsolation()
    {
        WithDirectory(directory =>
        {
            Write(directory, "Leaf.bas", """
                Module Leaf
                    Function Value() As Integer
                        Return 3
                    End Function
                End Module
                """);
            Write(directory, "Branch.bas", """
                Module Branch
                    Import Leaf
                    Function Value() As Integer
                        Return Leaf.Value()
                    End Function
                End Module
                """);
            var main = Write(directory, "main.bas", """
                Import Branch
                Print Branch.Value()
                Print Leaf.Value()
                """);
            using var output = new StringWriter();
            var error = ExpectError(() => BasicEngine.RunFile(main, output), "Leaf");
            if (output.ToString().Length != 0)
                throw new InvalidOperationException("An invisible transitive module allowed execution.");
            var bad = Write(directory, "Bad.bas", """
                Module Bad
                    Function CallRoot() As Integer
                        Return RootValue()
                    End Function
                End Module
                """);
            main = Write(directory, "main.bas", """
                Import Bad
                Function RootValue() As Integer
                    Return 10
                End Function
                Print Bad.CallRoot()
                """);
            error = ExpectError(() => BasicEngine.CheckFile(main), "RootValue");
            ExpectSource(error, bad);
        });
    }

    public static void MissingDuplicateAndCyclicImports()
    {
        WithDirectory(directory =>
        {
            var main = Write(directory, "main.bas", "Import Missing");
            ExpectError(() => BasicEngine.CheckFile(main), "import");
            Write(directory, "NotModule.bas", "Print 1");
            main = Write(directory, "main.bas", "Import NotModule");
            ExpectError(() => BasicEngine.CheckFile(main), "module");

            Write(directory, "A.bas", "Module A\nImport B\nEnd Module");
            Write(directory, "B.bas", "Module B\nImport A\nEnd Module");
            main = Write(directory, "main.bas", "Import A");
            var cycle = ExpectError(() => BasicEngine.CheckFile(main), "cycle");
            ExpectSource(cycle, Path.Combine(directory, "B.bas"));

            Write(directory, "Dup1.bas", "Module Dup\nEnd Module");
            Write(directory, "Dup2.bas", "Module Dup\nEnd Module");
            main = Write(directory, "main.bas", "Import \"Dup1.bas\"\nImport \"Dup2.bas\"");
            ExpectError(() => BasicEngine.CheckFile(main), "Dup");

            Write(directory, "Mismatch.bas", "Module Other\nEnd Module");
            main = Write(directory, "main.bas", "Import Mismatch");
            ExpectError(() => BasicEngine.CheckFile(main), "Mismatch");
        });
    }

    public static void SourceDiagnostics()
    {
        WithDirectory(directory =>
        {
            var broken = Write(directory, "Broken.bas", """
                Module Broken
                    Function Wrong() As Integer
                        Return "bad"
                    End Function
                End Module
                """);
            var main = Write(directory, "main.bas", """
                Import Broken
                Print 99
                """);
            using var output = new StringWriter();
            var error = ExpectError(() => BasicEngine.RunFile(main, output), "Integer");
            ExpectSource(error, broken);
            if (error.Span.Line != 3 || output.ToString().Length != 0)
                throw new InvalidOperationException("Static module diagnostic had wrong source line or unexpected output.");

            Write(directory, "Broken.bas", """
                Module Broken
                    Function Wrong() As Double
                        Return 1 / 0
                    End Function
                End Module
                """);
            main = Write(directory, "main.bas", "Import Broken\nPrint Broken.Wrong()");
            BasicEngine.CheckFile(main);
            error = ExpectError(() => BasicEngine.RunFile(main, output), "Division by zero");
            ExpectSource(error, broken);
            if (error.Span.Line != 3)
                throw new InvalidOperationException("Runtime module diagnostic had wrong source line.");
        });
    }

    public static void SessionImports()
    {
        WithDirectory(directory =>
        {
            var path = Write(directory, "Library file.bas", """
                Module Library
                    Function Size() As Integer
                        Return Len("abc")
                    End Function
                End Module
                """);
            var entry = Write(directory, "main.bas", "Import \"Library file.bas\"\nPrint Library.Size()");
            using var output = new StringWriter();
            var session = new BasicSession(output);
            session.LoadFile(entry);
            session.LoadFile(entry);
            session.Submit("""
                Function Len(value As String) As Integer
                    Return 90
                End Function
                Print Library.Size()
                Print Len("abc")
                """);
            session.Reset();
            ExpectError(() => session.Submit("Print Library.Size()"), "Library");
            session.LoadFile(path);
            session.Submit("Print Library.Size()");
            ExpectOutput(output, "3\n3\n3\n90\n3");
        });
    }

    public static void SessionImportRollback()
    {
        WithDirectory(directory =>
        {
            Write(directory, "Library.bas", """
                Module Library
                    Function GetValue() As Integer
                        Return 4
                    End Function
                End Module
                """);
            var entry = Write(directory, "entry.bas", "Import Library\nDim bad As Integer = \"bad\"");
            using var output = new StringWriter();
            var session = new BasicSession(output);
            ExpectError(() => session.LoadFile(entry), "Integer");
            ExpectError(() => session.Submit("Print Library.GetValue()"), "Library");
            Write(directory, "entry.bas", "Import Library\nPrint Library.GetValue()");
            session.LoadFile(entry);
            session.Submit("Print Library.GetValue()");
            ExpectOutput(output, "4\n4");
        });
    }

    public static void ModuleEnumAndTypeIsolation()
    {
        WithDirectory(directory =>
        {
            var library = Write(directory, "BadEnum.bas", """
                Module BadEnum
                    Function Value() As Integer
                        Return ToInt(Status.Ready)
                    End Function
                End Module
                """);
            var main = Write(directory, "main.bas", """
                Import BadEnum
                Enum Status
                    Ready
                End Enum
                Print BadEnum.Value()
                """);
            ExpectSource(ExpectError(() => BasicEngine.CheckFile(main), "Status"), library);

            library = Write(directory, "BadType.bas", """
                Module BadType
                    Function Make() As Item
                        Return New Item()
                    End Function
                End Module
                """);
            main = Write(directory, "main.bas", """
                Import BadType
                Class Item
                End Class
                Print BadType.Make()
                """);
            ExpectSource(ExpectError(() => BasicEngine.CheckFile(main), "Item"), library);

            library = Write(directory, "BadPrimitive.bas", """
                Module BadPrimitive
                    Class Integer
                    End Class
                End Module
                """);
            ExpectSource(ExpectError(() => BasicEngine.CheckFile(library), "built-in type"), library);
        });
    }

    public static void SessionInlineModules()
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        var incomplete = ExpectError(() => session.Submit("Module First\nFunction Value() As Integer\nReturn 3\nEnd Function"), "End Module");
        if (!incomplete.IsIncomplete)
            throw new InvalidOperationException("Expected an incomplete module declaration.");
        session.Submit("""
            Module First
                Function Value() As Integer
                    Return 3
                End Function
            End Module
            """);
        session.Submit("""
            Module Second
                Import First
                Function Value() As Integer
                    Return First.Value() * 2
                End Function
            End Module
            """);
        session.Submit("Print First.Value()\nPrint Second.Value()");
        ExpectOutput(output, "3\n6");
    }

    public static void SessionIncompleteDependencyRecovery()
    {
        WithDirectory(directory =>
        {
            var library = Write(directory, "Broken.bas", "Module Broken\nFunction Value() As Integer\nReturn 1\nEnd Function");
            var entry = Write(directory, "main.bas", "Import Broken");
            using var output = new StringWriter();
            var session = new BasicSession(output);
            var error = ExpectError(() => session.LoadFile(entry), "End Module");
            ExpectSource(error, library);
            if (error.IsIncomplete)
                throw new InvalidOperationException("An incomplete imported file must be a real interactive diagnostic.");

            Write(directory, "Broken.bas", "Module Broken\nFunction Value() As Integer\nReturn 1\nEnd Function\nEnd Module");
            session.LoadFile(entry);
            session.Submit("Print Broken.Value()");
            ExpectOutput(output, "1");
        });
    }

    public static void SessionModuleCache()
    {
        WithDirectory(directory =>
        {
            var library = Write(directory, "Cache.bas", "Module Cache\nFunction Value() As Integer\nReturn 1\nEnd Function\nEnd Module");
            var entry = Write(directory, "main.bas", "Import Cache\nPrint Cache.Value()");
            using var output = new StringWriter();
            var session = new BasicSession(output);
            session.LoadFile(entry);
            Write(directory, "Cache.bas", "Module Cache\nFunction Value() As Integer\nReturn 2\nEnd Function\nEnd Module");
            session.LoadFile(entry);
            session.LoadFile(library);
            session.Submit("Print Cache.Value()");
            session.Reset();
            session.LoadFile(entry);
            ExpectOutput(output, "1\n1\n1\n2");
        });
    }
    private static void WithDirectory(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("basiclang-modules-");
        try
        {
            action(directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string Write(string directory, string file, string source)
    {
        var path = Path.Combine(directory, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, source);
        return path;
    }

    private static BasicException ExpectError(Action action, string fragment)
    {
        try
        {
            action();
        }
        catch (BasicException ex) when (ex.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase))
        {
            return ex;
        }
        throw new InvalidOperationException($"Expected a BASIC diagnostic containing '{fragment}'.");
    }

    private static void ExpectSource(BasicException error, string expected)
    {
        if (!string.Equals(error.Span.SourceName, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected diagnostic in '{expected}', received '{error.Span.SourceName}'.");
    }

    private static void ExpectOutput(StringWriter output, string expected)
    {
        var actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        if (actual != expected)
            throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
    }
}
