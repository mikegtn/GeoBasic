using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeoBasic.Core;

/// <summary>Projects the declarations retained in a compiled module into an editor index.</summary>
internal static class CompiledModuleSymbols
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <param name="constants">The values that linking calculated, by qualified name.</param>
    public static void Write(ProgramSyntax module, IReadOnlyDictionary<string, LiteralExpr> constants, string path, TextWriter output)
    {
        var declarations = module.Classes.Select(Class)
            .Concat(module.Interfaces.Select(Interface))
            .Concat(module.Records.Select(Record))
            .Concat(module.Enums.Select(Enumeration))
            .Concat(module.Routines.Select(Routine))
            .Concat((module.Constants ?? []).Select(constant => Constant(constant, constants[$"{module.ModuleName}.{constant.Name}"].Value)))
            .OrderBy(symbol => symbol.Line)
            .ToArray();
        var imports = module.Imports.Select(import => import.IsPath
            ? new Import(Path: import.Target)
            : new Import(Name: import.Target)).ToArray();
        var document = new Document(path, module.ModuleName!, declarations, imports, [], []);
        output.WriteLine(JsonSerializer.Serialize(document, JsonOptions));
    }

    private static Symbol Class(ClassDecl declaration)
    {
        var bases = declaration.BaseTypeName is { } parent
            ? new[] { parent }.Concat(declaration.Interfaces).ToArray()
            : declaration.Interfaces;
        return new Symbol(declaration.Name, "class", "", Line(declaration))
        {
            Members = declaration.Members.Select(Member).ToArray(),
            TypeParameters = declaration.TypeParameters,
            TypeConstraints = declaration.TypeConstraints,
            Bases = bases,
            Abstract = declaration.IsAbstract,
            Description = declaration.IsAbstract ? "Abstract class." : null
        };
    }

    private static Symbol Interface(InterfaceDecl declaration) =>
        new(declaration.Name, "interface", "", Line(declaration))
        {
            Members = declaration.Members.Select(Member).ToArray(),
            TypeParameters = declaration.TypeParameters,
            TypeConstraints = declaration.TypeConstraints,
            Bases = declaration.BaseInterfaces
        };

    private static Symbol Record(RecordDecl declaration) =>
        new(declaration.Name, "type", "", Line(declaration))
        {
            Members = declaration.Fields.Select(Member).ToArray(),
            Bases = []
        };

    private static Symbol Enumeration(EnumDecl declaration) =>
        new(declaration.Name, "enum", "", Line(declaration))
        {
            Members = declaration.Members.Select(member =>
            {
                var value = member.Value.ToString(CultureInfo.InvariantCulture);
                return new Symbol(member.Name, "enumMember", declaration.Name, Line(member))
                {
                    Value = value,
                    Description = $"Enumeration value {value}."
                };
            }).ToArray(),
            Bases = []
        };

    private static Symbol Constant(ConstStmt declaration, object? value)
    {
        var (type, text) = value switch
        {
            long number => ("Integer", number.ToString(CultureInfo.InvariantCulture)),
            double number => ("Double", number.ToString("R", CultureInfo.InvariantCulture)),
            bool truth => ("Boolean", truth ? "True" : "False"),
            _ => ("String", $"\"{((string)value!).Replace("\"", "\"\"")}\"")
        };
        return new Symbol(declaration.Name, "constant", type, Line(declaration))
        {
            Value = text,
            Description = $"Constant with the value {text}."
        };
    }

    private static Symbol Member(MemberDecl declaration) => declaration switch
    {
        RoutineDecl routine => Routine(routine),
        FieldDecl field => new Symbol(field.Name, "field", field.TypeName, Line(field))
        {
            Access = AccessName(field.Access)
        },
        PropertyDecl property => new Symbol(property.Name, "property", property.TypeName, Line(property))
        {
            Access = AccessName(property.Access),
            ReadOnly = property.IsReadOnly,
            Abstract = property.VirtualKind == VirtualKind.Abstract,
            VirtualKind = VirtualKindName(property.VirtualKind),
            Description = property.IsReadOnly ? "Read-only property." : null
        },
        _ => throw new InvalidOperationException($"Unhandled module member {declaration.GetType().Name}.")
    };

    private static Symbol Routine(RoutineDecl declaration) =>
        new(declaration.Name, "routine", declaration.ReturnType ?? "", Line(declaration))
        {
            Access = AccessName(declaration.Access),
            TypeParameters = declaration.TypeParameters,
            TypeConstraints = declaration.TypeConstraints,
            Parameters = declaration.Parameters.Select(parameter => $"{parameter.Name} As {parameter.TypeName}").ToArray(),
            Abstract = declaration.VirtualKind == VirtualKind.Abstract,
            VirtualKind = VirtualKindName(declaration.VirtualKind),
            Description = declaration.VirtualKind == VirtualKind.Abstract ? "Abstract routine." : null
        };

    private static int Line(SyntaxNode node) => Math.Max(0, node.Span.Line - 1);
    private static string AccessName(Access access) => access.ToString().ToLowerInvariant();
    private static string? VirtualKindName(VirtualKind kind) => kind == VirtualKind.None ? null : kind.ToString().ToLowerInvariant();

    private sealed record Document(string FileName, string Name, IReadOnlyList<Symbol> Declarations,
        IReadOnlyList<Import> Imports, IReadOnlyList<object> Scopes, IReadOnlyList<object> Variables);

    private sealed record Import(string? Name = null, string? Path = null);

    private sealed record Symbol(string Name, string Kind, string Type, int Line)
    {
        public IReadOnlyList<Symbol>? Members { get; init; }
        public IReadOnlyList<string>? Bases { get; init; }
        public IReadOnlyList<string>? Parameters { get; init; }
        public IReadOnlyList<string>? TypeParameters { get; init; }
        public IReadOnlyDictionary<string, IReadOnlyList<string>>? TypeConstraints { get; init; }
        public string? Access { get; init; }
        public bool? Abstract { get; init; }
        public string? VirtualKind { get; init; }
        public bool? ReadOnly { get; init; }
        public string? Value { get; init; }
        public string? Description { get; init; }
    }
}
