using GeoBasic.Core;

internal static class GenericConstraintTests
{
    public static void ConstraintChecks()
    {
        const string valid = """
            Interface ILabel(Of T)
                Function Label() As T
            End Interface
            Class Ticket Implements ILabel(Of String)
                Public Function Label() As String
                    Return "ticket"
                End Function
            End Class
            Class Factory(Of T As {Class, ILabel(Of String), New})
                Public Function Create() As T
                    Return New T()
                End Function
            End Class
            Function NameOf(Of T As ILabel(Of String))(item As T) As String
                Return item.Label()
            End Function
            Function Number(Of T As Structure)(item As T) As T
                Return item
            End Function
            Interface IScalar(Of T As Structure)
                Function Value() As T
            End Interface
            Class Scalar Implements IScalar(Of Integer)
                Public Function Value() As Integer
                    Return 5
                End Function
            End Class
            Class Parent
            End Class
            Class Child Inherits Parent
            End Class
            Function SameFamily(Of T, U As T)(baseValue As T, childValue As U) As Boolean
                Return True
            End Function
            Dim maker = New Factory(Of Ticket)()
            Print NameOf(maker.Create())
            Print Number(42)
            Dim scalar As IScalar(Of Integer) = New Scalar()
            Print scalar.Value()
            Print SameFamily(Of Parent,Child)(New Parent(), New Child())
            """;
        using var sourceOutput = new StringWriter();
        BasicEngine.Run(valid, sourceOutput);
        Require(Normalize(sourceOutput.ToString()) == "ticket\n42\n5\nTrue\n", "Unexpected constrained program output.");
        WithFiles(directory =>
        {
            string path = Path.Combine(directory, "main.bas");
            string compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, valid);
            BasicEngine.CompileFile(path, compiled);
            using var compiledOutput = new StringWriter();
            BasicEngine.RunFile(compiled, compiledOutput);
            Require(Normalize(compiledOutput.ToString()) == Normalize(sourceOutput.ToString()), "Constrained bytecode execution differs.");
        });

        var invalid = new[]
        {
            "Function Ref(Of T As Class)(value As T) As T\nReturn value\nEnd Function\nPrint Ref(1)",
            "Function Value(Of T As Structure)(value As T) As T\nReturn value\nEnd Function\nDim x = New List(Of Integer)()\nPrint Value(x)",
            "Interface IName\nFunction Name() As String\nEnd Interface\nFunction Make(Of T As IName)(value As T) As T\nReturn value\nEnd Function\nPrint Make(42)",
            "Class Locked\nPrivate Sub New()\nEnd Sub\nEnd Class\nFunction Make(Of T As New)() As T\nReturn New T()\nEnd Function\nDim x = Make(Of Locked)()",
            "Abstract Class Base\nEnd Class\nFunction Make(Of T As New)() As T\nReturn New T()\nEnd Function\nDim x = Make(Of Base)()",
            "Class Box(Of T As Missing)\nEnd Class\nDim x = New Box(Of Integer)()",
            "Interface IScalar(Of T As Structure)\nEnd Interface\nClass Invalid Implements IScalar(Of List(Of Integer))\nEnd Class",
            "Class Box(Of T As Missing)\nEnd Class"
        };
        foreach (string source in invalid)
            ExpectError(source, "constraint");
        ExpectError("Class Box(Of T As {Class,Structure})\nEnd Class\nDim x = New Box(Of Integer)()", "constraint");
        ExpectError("Function F(Of T As {Class,Class})(x As T) As T\nReturn x\nEnd Function", "constraint");
    }

    private static void ExpectError(string source, string message)
    {
        try
        {
            BasicEngine.Check(source);
            throw new InvalidOperationException($"Expected constraint diagnostic for: {source}");
        }
        catch (BasicException ex) when (ex.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { }
    }

    private static string Normalize(string value) => value.Replace("\r\n", "\n");

    private static void WithFiles(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-constraints-");
        try { action(directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
