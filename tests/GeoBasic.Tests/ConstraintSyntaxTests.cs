using GeoBasic.Core;

internal static class ConstraintSyntaxTests
{
    public static void ParseDeclarations()
    {
        var parsed = Parser.Parse("""
            Interface Shape(Of T As Class)
                Function Map(Of U As {Shape(Of T), New})(value As U) As U
            End Interface
            Abstract Class Storage(Of T As {Class, New}, U As T) Implements Shape(Of T)
                Public Abstract Function Map(Of V As {Shape(Of T), New})(value As V) As V
            End Class
            Class Other(Of T As Class) Inherits Storage(Of T,T)
                Public Overrides Function Map(Of V As {Shape(Of T), New})(value As V) As V
                    Return value
                End Function
            End Class
            Function Identity(Of T As Structure)(value As T) As T
                Return value
            End Function
            """);
        var contract = parsed.Interfaces[0];
        Equal(contract.TypeParameters![0], "T");
        Equal(contract.TypeConstraints!["T"][0], "Class");
        var method = (RoutineDecl)contract.Members[0];
        Equal(method.TypeParameters![0], "U");
        Equal(method.TypeConstraints!["U"][0], "Shape(Of T)");
        Equal(method.TypeConstraints["U"][1], "New");
        var storage = parsed.Classes[0];
        Equal(storage.Interfaces[0], "Shape(Of T)");
        Equal(storage.TypeConstraints!["T"][1], "New");
        Equal(storage.TypeConstraints["U"][0], "T");
        var abstractMethod = (RoutineDecl)storage.Members[0];
        Equal(abstractMethod.VirtualKind.ToString(), "Abstract");
        Equal(abstractMethod.TypeConstraints!["V"][0], "Shape(Of T)");
        var overrides = (RoutineDecl)parsed.Classes[1].Members[0];
        Equal(overrides.VirtualKind.ToString(), "Overrides");
        Equal(parsed.Routines[0].TypeConstraints!["T"][0], "Structure");

        ExpectError("Class Box(Of T As {})\nEnd Class", "constraint");
        ExpectError("Class Box(Of T As {Class, Class})\nEnd Class", "Duplicate");
        ExpectError("Class Box(Of T As {Class, Structure})\nEnd Class", "Class and Structure");
        ExpectError("Interface Box(Of T, t)\nEnd Interface", "Duplicate");
        ExpectError("Class Box\nPublic Sub New(Of T)()\nEnd Sub\nEnd Class", "constructor");
    }

    private static void Equal(string actual, string expected)
    {
        if (actual != expected)
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    private static void ExpectError(string source, string expected)
    {
        try
        {
            Parser.Parse(source);
            throw new InvalidOperationException("Expected a parser error.");
        }
        catch (BasicException error) when (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase)) { }
    }
}
