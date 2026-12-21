using GeoBasic.Core;
using System.Text.Json;

internal static class GenericTests
{
    public static void CompilationAndModules()
    {
        string root = Path.Combine(Path.GetTempPath(), "geobasic-generics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string module = Path.Combine(root, "Utilities.bas");
            string library = Path.ChangeExtension(module, ".blc");
            string entry = Path.Combine(root, "Main.bas");
            string executable = Path.ChangeExtension(entry, ".blc");
            File.WriteAllText(module, """
                Module Utilities
                    Class Box(Of T)
                        Public Property Value As T
                        Public Sub New(item As T)
                            Me.Value = item
                        End Sub
                    End Class
                    Class Label
                        Public Property Text As String
                    End Class
                    Function Identity(Of T)(item As T) As T
                        Return item
                    End Function
                    Function Wrap(Of T)(item As T) As Box(Of T)
                        Return New Box(Of T)(Identity(Of T)(item))
                    End Function
                    Function Ready() As Integer
                        Return Identity(Of Integer)(17)
                    End Function
                End Module
                """);
            BasicEngine.CompileFile(module, library);
            File.Delete(module);

            File.WriteAllText(entry, """
                Import Utilities
                Class Derived Inherits Utilities.Box(Of Integer)
                    Public Sub New(value As Integer)
                        MyBase.New(value)
                    End Sub
                End Class
                Dim one As Utilities.Box(Of Integer) = Utilities.Wrap(Of Integer)(42)
                Dim two = Utilities.Wrap(Of String)("hello")
                Dim nested = Utilities.Wrap(Of Utilities.Box(Of Integer))(one)
                Dim label = New Utilities.Label()
                label.Text = "qualified"
                Dim labeled = Utilities.Wrap(Of Utilities.Label)(label)
                Dim derived = New Derived(81)
                Print one.Value
                Print two.Value
                Print nested.Value.Value
                Print labeled.Value.Text
                Print Utilities.Ready()
                Print derived.Value
                """);
            const string expected = "42\nhello\n42\nqualified\n17\n81\n";
            Equal(Run(entry), expected);
            BasicEngine.CompileFile(entry, executable);
            Equal(Run(executable), expected);

            using var symbols = new StringWriter();
            BasicEngine.WriteSymbols(library, symbols);
            using var json = JsonDocument.Parse(symbols.ToString());
            var declarations = json.RootElement.GetProperty("declarations").EnumerateArray().ToArray();
            Equal(declarations.Single(item => item.GetProperty("name").GetString() == "Box")
                .GetProperty("typeParameters")[0].GetString(), "T");
            Equal(declarations.Single(item => item.GetProperty("name").GetString() == "Wrap")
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
            Class Box(Of T)
                Public Property Value As T
            End Class
            Function Identity(Of T)(item As T) As T
                Return item
            End Function
            """);
        session.Submit("Dim one = New Box(Of Integer)()\none.Value = Identity(Of Integer)(7)");
        session.Submit("Dim two = New Box(Of String)()\ntwo.Value = Identity(Of String)(\"word\")");
        session.Submit("Print one.Value\nPrint two.Value");
        Equal(output.ToString().Replace("\r\n", "\n"), "7\nword\n");

        ExpectError("Class Box(Of T)\nEnd Class\nDim value As Box", "requires explicit");
        ExpectError("Class Box(Of T)\nEnd Class\nDim value As Box(Of Integer,String)", "expects 1");
        ExpectError("Function Identity(Of T)(value As T) As T\nReturn value\nEnd Function\nPrint Identity(Of Missing)(1)", "Unknown");
        ExpectError("Function Identity(Of T)(value As T) As T\nReturn value\nEnd Function\nPrint Identity(Of String)(1)", "String");
        ExpectError("Class Box(Of T)\nPublic Property Value As T\nEnd Class\nDim one = New Box(Of Integer)()\nDim two As Box(Of String) = one", "Box(Of String)");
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
