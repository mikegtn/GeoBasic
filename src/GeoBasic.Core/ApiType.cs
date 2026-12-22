namespace GeoBasic.Core;

// The native base participates in the ordinary class hierarchy. Its declarations
// describe the API contract, while its members are executed by the runtime.
// It is linked in from the trusted runtime and never read from bytecode metadata.
internal static class ApiType
{
    public const string Name = "API";
    private static readonly SourceSpan Span = new(1, 1) { SourceName = "<native API>" };

    public static bool IsNamed(string name) => name.Equals(Name, StringComparison.OrdinalIgnoreCase);

    public static ProgramSyntax Include(ProgramSyntax program)
    {
        var existing = program.Classes.FirstOrDefault(declaration => IsNamed(declaration.Name));
        if (existing is not null)
        {
            if (existing.IsNativeApi) return program;
            throw new BasicException(existing.Span, "Class name 'API' conflicts with a built-in type.");
        }

        return program with { Classes = [CreateDeclaration(), .. program.Classes] };
    }

    public static ProgramSyntax ExcludeFromMetadata(ProgramSyntax program) => program with
    {
        Classes = program.Classes.Where(declaration => !declaration.IsNativeApi).ToArray()
    };

    private static ClassDecl CreateDeclaration() => new(Name,
    [
        Routine("New", null, []),
        Property("Endpoint"), Property("AuthType"), Property("AuthToken", writeOnly: true),
        Property("AuthUser"), Property("AuthHeader"),
        Routine("SetHeader", null, [("name", "String"), ("value", "String")]),
        Routine("RemoveHeader", null, [("name", "String")]),
        Routine("ClearHeaders", null, []),
        Routine("Request", "HttpResponse", [("method", "String"), ("path", "String"), ("body", "String?"), ("contentType", "String?")]),
        Routine("Get", "HttpResponse", [("path", "String")]),
        Routine("Delete", "HttpResponse", [("path", "String")]),
        Routine("Post", "HttpResponse", [("path", "String"), ("body", "String"), ("contentType", "String?")]),
        Routine("Put", "HttpResponse", [("path", "String"), ("body", "String"), ("contentType", "String?")]),
        Routine("Patch", "HttpResponse", [("path", "String"), ("body", "String"), ("contentType", "String?")]),
        Routine("Discover", "JsonValue", [("path", "String")]),
        Routine("ConnectMCP", "MCPServer", [("path", "String")]),
        Routine("Call", "HttpResponse", [("method", "String"), ("path", "String"), ("body", "String?"), ("contentType", "String?")])
            with { Access = Access.Protected, VirtualKind = VirtualKind.Overridable }
    ], Span) { IsNativeApi = true };

    private static PropertyDecl Property(string name, bool writeOnly = false) =>
        new(name, Access.Public, "String", false, writeOnly ? null : [], [], Span);

    private static RoutineDecl Routine(string name, string? result, (string Name, string Type)[] parameters) =>
        new(name, Access.Public, parameters.Select(parameter => new Parameter(parameter.Name, parameter.Type, Span)).ToArray(), result, [], Span);

    public static int MinimumArguments(RoutineDecl routine) => routine.Name.ToUpperInvariant() switch
    {
        "REQUEST" or "POST" or "PUT" or "PATCH" => 2,
        "DISCOVER" or "CONNECTMCP" => 0,
        _ => routine.Parameters.Count
    };

    public static bool UsesVirtualCall(string name) => name.ToUpperInvariant() is "REQUEST" or "GET" or "DELETE" or "POST" or "PUT" or "PATCH";
}
