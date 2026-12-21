using GeoBasic.Core;
using System.Text.Json;

internal static class GenericMethodTests
{
    public static void CompilationAndModules()
    {
        string root = Path.Combine(Path.GetTempPath(), "geobasic-methods-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string module = Path.Combine(root, "Utilities.bas");
            string library = Path.ChangeExtension(module, ".blc");
            string main = Path.Combine(root, "Main.bas");
            string executable = Path.ChangeExtension(main, ".blc");
            File.WriteAllText(module, """
                Module Utilities
                    Class Box(Of T)
                        Private value As T
                        Public Sub New(item As T)
                            Me.value = item
                        End Sub
                        Public Function Read() As T
                            Return Me.value
                        End Function
                        Private Function PairWith(Of U)(item As U) As Dictionary(Of U,T)
                            Dim map = New Dictionary(Of U,T)()
                            map.Add(item, Me.value)
                            Return map
                        End Function
                        Public Function Wrap(Of U)(item As U) As Dictionary(Of U,T)
                            Return Me.PairWith(item)
                        End Function
                        Public Function Repeat(Of U)(item As U, count As Integer) As U
                            If count = 0 Then
                                Return item
                            End If
                            Return Me.Repeat(item, count - 1)
                        End Function
                    End Class
                    Class Factory
                        Public Function Identity(Of T)(value As T) As T
                            Return value
                        End Function
                        Public Function Choose(Of T)(value As T, other As T) As T
                            Return value
                        End Function
                    End Class
                    Function First(Of T)(items As List(Of T)) As T
                        Return items[0]
                    End Function
                    Function Ready() As Integer
                        Dim factory = New Factory()
                        Return factory.Identity(17)
                    End Function
                End Module
                """);
            BasicEngine.CompileFile(module, library);
            File.Delete(module);
            File.WriteAllText(main, """
                Import Utilities
                Class Derived Inherits Utilities.Factory
                End Class
                Function Identity(Of T)(value As T) As T
                    Return value
                End Function
                Function FirstArray(Of T)(items As T[]) As T
                    Return items[0]
                End Function
                Dim b = New Utilities.Box(42)
                Print b.Read()
                Dim mapped = b.Wrap("answer")
                Print mapped["answer"]
                Print b.Repeat(Of String)("recursive", 3)
                Dim factory = New Derived()
                Print factory.Identity(19)
                Print factory.Identity(Of String)("explicit")
                Print Utilities.Ready()
                Dim list = New List(Of String)()
                list.Add("nested")
                Print Utilities.First(list)
                Print FirstArray(New Integer[1])
                Print Identity("inferred")
                Print (11).Identity()
                Print factory.Choose(Of Double)(9, 10.5)
                """);
            const string expected = "42\n42\nrecursive\n19\nexplicit\n17\nnested\n0\ninferred\n11\n9\n";
            Equal(Run(main), expected);
            BasicEngine.CompileFile(main, executable);
            Equal(Run(executable), expected);
            using var symbols = new StringWriter();
            BasicEngine.WriteSymbols(library, symbols);
            using var json = JsonDocument.Parse(symbols.ToString());
            var factory = json.RootElement.GetProperty("declarations").EnumerateArray()
                .Single(item => item.GetProperty("name").GetString() == "Factory");
            Equal(factory.GetProperty("members").EnumerateArray()
                .Single(item => item.GetProperty("name").GetString() == "Identity")
                .GetProperty("typeParameters")[0].GetString(), "T");
            File.Delete(library);
            Equal(Run(executable), expected);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    public static void InteractiveAndValidation()
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("""
            Class Tool
                Private total As Integer
                Public Function Recall(Of T)(value As T) As T
                    Me.total = Me.total + 1
                    Return value
                End Function
                Public Function Count() As Integer
                    Return Me.total
                End Function
            End Class
            Function Identity(Of T)(value As T) As T
                Return value
            End Function
            """);
        session.Submit("Dim worker = New Tool()");
        session.Submit("Print worker.Recall(7)");
        session.Submit("Print worker.Recall(\"word\")");
        session.Submit("Print worker.Count()");
        session.Submit("Print Identity(\"ready\")");
        Equal(output.ToString().Replace("\r\n", "\n"), "7\nword\n2\nready\n");
        ExpectError("Function Identity(Of T)(x As T) As T\nReturn x\nEnd Function\nPrint Identity(Nothing)", "Cannot infer");
        ExpectError("Function Both(Of T)(x As T,y As T) As T\nReturn x\nEnd Function\nPrint Both(1,\"word\")", "Conflicting inferred types");
        ExpectError("Function Output(Of T)() As T\nDim value As T\nReturn value\nEnd Function\nPrint Output()", "Cannot infer");
        ExpectError("Class Maker(Of T)\nEnd Class\nDim result = New Maker()", "Cannot infer");
        ExpectError("Class BaseClass\nPublic Overridable Function Identity(Of T)(value As T) As T\nReturn value\nEnd Function\nEnd Class", "non-virtual");
        ExpectError("Class Holder\nPrivate Function Identity(Of T)(value As T) As T\nReturn value\nEnd Function\nEnd Class\nDim h = New Holder()\nPrint h.Identity(1)", "private");
        ExpectError("Class ParentClass\nPublic Sub Method(Of T)(value As T)\nEnd Sub\nEnd Class\nClass ChildClass Inherits ParentClass\nPublic Sub Method(value As Integer)\nEnd Sub\nEnd Class", "hide an inherited generic method");
    }

    private static string Run(string path)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        return output.ToString().Replace("\r\n", "\n");
    }

    private static void Equal(string? actual, string expected)
    {
        if (actual != expected)
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    private static void ExpectError(string source, string expected)
    {
        try
        {
            BasicEngine.Check(source);
            throw new InvalidOperationException($"Expected diagnostic containing '{expected}'.");
        }
        catch (BasicException error) when (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase)) { }
    }
}
