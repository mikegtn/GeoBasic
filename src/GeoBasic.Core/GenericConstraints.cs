namespace GeoBasic.Core;

/// <summary>Checks concrete generic arguments against their substituted constraints.</summary>
internal static class GenericConstraints
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Scalars = new(Names)
    {
        "Integer", "Double", "Decimal", "Boolean", "String", "DateTime", "Duration"
    };
    private static readonly HashSet<string> NativeReferences = new(Names)
    {
        "Exception", "CsvTable", "DataSnapshot", "DataCursor", "JsonValue", "HttpResponse",
        McpBindings.ServerType, McpBindings.ToolType, McpBindings.PromptType, McpBindings.ResourceType, McpBindings.BinaryType, McpBindings.ProgramResultType, PatternLibrary.MatchResultType,
        InferenceBindings.ConversationType, InferenceBindings.StreamType, MapBindings.ViewType, MapBindings.LayerType,
        UiBindings.WindowType, UiBindings.ElementType, UiBindings.EventType, UiBindings.CanvasType,
        DatabaseBindings.DatabaseType, DatabaseBindings.QueryType, DatabaseBindings.ValueType, DatabaseBindings.ExpressionType,
        DatabaseBindings.ColumnType, DatabaseBindings.TableType, DatabaseBindings.MigrationType, DatabaseBindings.WindowType
    };

    public static void Validate(ProgramSyntax program, string argumentType, IReadOnlyList<string> requirements, SourceSpan span)
    {
        foreach (string requirement in requirements)
        {
            bool satisfies;
            if (Names.Equals(requirement, "Class"))
                satisfies = IsReference(program, argumentType);
            else if (Names.Equals(requirement, "Structure"))
                satisfies = IsValue(program, argumentType);
            else if (Names.Equals(requirement, "New"))
                satisfies = HasDefaultConstructor(program, argumentType);
            else
            {
                if (!IsKnown(program, requirement))
                    throw new BasicException(span, $"Unknown generic type constraint '{requirement}'.");
                satisfies = IsNominallyAssignable(program, requirement, argumentType);
            }

            if (!satisfies)
                throw new BasicException(span, $"Type argument '{argumentType}' does not satisfy constraint '{requirement}'.");
        }
    }

    private static bool IsValue(ProgramSyntax program, string type) =>
        Scalars.Contains(type) || program.Records.Any(item => Names.Equals(item.Name, type)) ||
        program.Enums.Any(item => Names.Equals(item.Name, type));

    private static bool IsReference(ProgramSyntax program, string type) =>
        NativeReferences.Contains(type) || type.EndsWith("[]", StringComparison.Ordinal) ||
        FindClass(program, type) is not null || FindInterface(program, type) is not null || IsNativeGeneric(type);

    private static bool IsKnown(ProgramSyntax program, string type) =>
        IsValue(program, type) || IsReference(program, type) || Names.Equals(type, "Integer?") || Names.Equals(type, "Decimal?") || Names.Equals(type, "String?");

    private static bool IsNativeGeneric(string type) =>
        GenericTypeNames.TryParse(type, out var name, out _) &&
        (Names.Equals(name, "List") || Names.Equals(name, "Dictionary") || Names.Equals(name, "KeyValuePair"));

    private static bool HasDefaultConstructor(ProgramSyntax program, string type)
    {
        if (program.Records.Any(item => Names.Equals(item.Name, type)))
            return true;
        if (GenericTypeNames.TryParse(type, out var name, out _) &&
            (Names.Equals(name, "List") || Names.Equals(name, "Dictionary")))
            return true;
        var declaration = FindClass(program, type);
        if (declaration is null || declaration.IsAbstract)
            return false;
        var constructor = declaration.Members.OfType<RoutineDecl>()
            .FirstOrDefault(member => Names.Equals(member.Name, "New"));
        return constructor is null || (constructor.Access == Access.Public && constructor.Parameters.Count == 0);
    }

    private static bool IsNominallyAssignable(ProgramSyntax program, string expected, string actual)
    {
        // Constraints express type identity, class inheritance and interface implementation.
        // Numeric widening and runtime casts are irrelevant to generic type arguments.
        var pending = new Stack<string>();
        var visited = new HashSet<string>(Names);
        pending.Push(actual);
        while (pending.TryPop(out var type))
        {
            if (!visited.Add(type))
                continue;
            if (Names.Equals(expected, type))
                return true;
            if (FindClass(program, type) is { } declaration)
            {
                if (declaration.BaseTypeName is { } parent)
                    pending.Push(parent);
                foreach (string contract in declaration.Interfaces)
                    pending.Push(contract);
            }
            else if (FindInterface(program, type) is { } contract)
            {
                foreach (string parent in contract.BaseInterfaces)
                    pending.Push(parent);
            }
        }
        return false;
    }

    private static ClassDecl? FindClass(ProgramSyntax program, string name) =>
        program.Classes.FirstOrDefault(item => Names.Equals(item.Name, name));

    private static InterfaceDecl? FindInterface(ProgramSyntax program, string name) =>
        program.Interfaces.FirstOrDefault(item => Names.Equals(item.Name, name));
}
