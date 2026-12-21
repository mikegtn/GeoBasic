namespace GeoBasic.Core;

/// <summary>Instantiates generic declarations referenced by each closed program.</summary>
internal sealed class GenericSpecializer
{
    private const int MaxSpecializations = 512;
    private const int MaxTypeNameLength = 8192;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] BuiltinTypes =
        ["Integer", "Double", "Boolean", "String", "DateTime", "Duration", "CsvTable", "JsonValue", "Exception", "Integer?", "List", "Dictionary"];
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>(Names);

    private readonly ProgramSyntax program;
    private readonly Dictionary<string, string> typeNames = new(Names);
    private readonly Dictionary<string, ClassDecl> genericClasses = new(Names);
    private readonly Dictionary<string, RoutineDecl> genericRoutines = new(Names);
    private readonly Dictionary<string, string> specializedClasses = new(Names);
    private readonly Dictionary<string, string> specializedRoutines = new(Names);
    private readonly List<ClassDecl> generatedClasses = [];
    private readonly List<RoutineDecl> generatedRoutines = [];

    private GenericSpecializer(ProgramSyntax program)
    {
        this.program = program;
        foreach (var builtin in BuiltinTypes)
            typeNames.Add(builtin, builtin);
        foreach (var declaration in program.Classes)
        {
            typeNames.TryAdd(declaration.Name, declaration.Name);
            if (declaration.TypeParameters is not null && !genericClasses.TryAdd(declaration.Name, declaration))
                throw Error(declaration.Span, $"Duplicate generic class '{declaration.Name}'.");
        }
        foreach (var declaration in program.Records)
            typeNames.TryAdd(declaration.Name, declaration.Name);
        foreach (var declaration in program.Enums)
            typeNames.TryAdd(declaration.Name, declaration.Name);
        foreach (var declaration in program.Interfaces)
            typeNames.TryAdd(declaration.Name, declaration.Name);
        foreach (var routine in program.Routines)
            if (routine.TypeParameters is not null && !genericRoutines.TryAdd(routine.Name, routine))
                throw Error(routine.Span, $"Duplicate generic routine '{routine.Name}'.");

        // Templates disappear after instantiation, so validate their names before lowering.
        var typeDeclarations = program.Classes.Select(item => (item.Name, item.Span))
            .Concat(program.Records.Select(item => (item.Name, item.Span)))
            .Concat(program.Enums.Select(item => (item.Name, item.Span)))
            .Concat(program.Interfaces.Select(item => (item.Name, item.Span)));
        foreach (var (name, span) in typeDeclarations)
            if (genericClasses.ContainsKey(name) && (BuiltinTypes.Contains(name, Names) ||
                typeDeclarations.Count(item => Names.Equals(item.Name, name)) != 1))
                throw Error(span, $"Duplicate or reserved generic class '{name}'.");
        foreach (var routine in program.Routines)
            if (genericRoutines.ContainsKey(routine.Name) &&
                program.Routines.Count(item => Names.Equals(item.Name, routine.Name)) != 1)
                throw Error(routine.Span, $"Duplicate generic routine '{routine.Name}'.");
    }

    public static ProgramSyntax Expand(ProgramSyntax program) => new GenericSpecializer(program).Expand();

    public static bool IsSpecialization(string name) => name.Contains("(Of ", StringComparison.OrdinalIgnoreCase);

    private ProgramSyntax Expand()
    {
        var classes = program.Classes.Where(item => item.TypeParameters is null).Select(item => Class(item, Empty)).ToArray();
        var routines = program.Routines.Where(item => item.TypeParameters is null).Select(item => Routine(item, Empty)).ToArray();
        var records = program.Records.Select(item => item with
        {
            Fields = item.Fields.Select(field => Field(field, Empty)).ToArray()
        }).ToArray();
        var interfaces = program.Interfaces.Select(item => item with
        {
            Members = item.Members.Select(member => Member(member, Empty)).ToArray(),
            BaseInterfaces = item.BaseInterfaces.Select(name => TypeName(name, item.Span, Empty)).ToArray()
        }).ToArray();
        var statements = Statements(program.Statements, Empty);
        return program with
        {
            Classes = classes.Concat(generatedClasses).ToArray(),
            Routines = routines.Concat(generatedRoutines).ToArray(),
            Records = records,
            Interfaces = interfaces,
            Statements = statements
        };
    }

    private static BasicException Error(SourceSpan span, string message) => new(span, message);

    private string TypeName(string name, SourceSpan span, IReadOnlyDictionary<string, string> bindings, bool strict = false)
    {
        if (name.EndsWith("[]", StringComparison.Ordinal))
            return TypeName(name[..^2], span, bindings, strict) + "[]";
        if (name.EndsWith('?'))
            return TypeName(name[..^1], span, bindings, strict) + "?";
        if (bindings.TryGetValue(name, out var substituted))
            return substituted;

        if (GenericTypeNames.TryParse(name, out var definition, out var arguments))
        {
            var concrete = arguments.Select(argument => TypeName(argument, span, bindings, strict: true)).ToArray();
            if (Names.Equals(definition, "List") || Names.Equals(definition, "Dictionary"))
            {
                var builtin = Names.Equals(definition, "List") ? "List" : "Dictionary";
                int arity = builtin == "List" ? 1 : 2;
                if (concrete.Length != arity)
                    throw Error(span, $"Generic type '{builtin}' expects {arity} type argument(s).");
                return GenericTypeNames.Format(builtin, concrete);
            }
            if (!genericClasses.TryGetValue(definition, out var template))
                throw Error(span, $"Unknown generic class '{definition}'.");
            return InstantiateClass(template, concrete, span);
        }

        if (genericClasses.ContainsKey(name))
            throw Error(span, $"Generic class '{name}' requires explicit type arguments.");
        if (strict)
        {
            if (!typeNames.TryGetValue(name, out var canonical) || Names.Equals(name, "List") || Names.Equals(name, "Dictionary"))
                throw Error(span, $"Unknown or incomplete type '{name}'.");
            return canonical;
        }
        return name;
    }

    private string? OptionalType(string? name, SourceSpan span, IReadOnlyDictionary<string, string> bindings) =>
        name is null ? null : TypeName(name, span, bindings);

    private void CheckLimit(string name, SourceSpan span)
    {
        if (name.Length > MaxTypeNameLength || specializedClasses.Count + specializedRoutines.Count >= MaxSpecializations)
            throw Error(span, "Generic specialization limit exceeded. Check for recursive instantiation with changing type arguments.");
    }

    private static Dictionary<string, string> Bind(string name, IReadOnlyList<string> parameters,
        IReadOnlyList<string> arguments, SourceSpan span)
    {
        if (parameters.Count != arguments.Count)
            throw Error(span, $"Generic declaration '{name}' expects {parameters.Count} type argument(s), received {arguments.Count}.");
        var result = new Dictionary<string, string>(Names);
        for (int i = 0; i < parameters.Count; i++)
            if (!result.TryAdd(parameters[i], arguments[i]))
                throw Error(span, $"Duplicate type parameter '{parameters[i]}'.");
        return result;
    }

    private string InstantiateClass(ClassDecl template, IReadOnlyList<string> arguments, SourceSpan span)
    {
        string name = GenericTypeNames.Format(template.Name, arguments);
        if (specializedClasses.TryGetValue(name, out var prior))
            return prior;
        CheckLimit(name, span);
        var bindings = Bind(template.Name, template.TypeParameters!, arguments, span);
        specializedClasses.Add(name, name);
        generatedClasses.Add(Class(template, bindings) with { Name = name, TypeParameters = null });
        return name;
    }

    private string InstantiateRoutine(RoutineDecl template, IReadOnlyList<string> arguments, SourceSpan span)
    {
        string name = GenericTypeNames.Format(template.Name, arguments);
        if (specializedRoutines.TryGetValue(name, out var prior))
            return prior;
        CheckLimit(name, span);
        var bindings = Bind(template.Name, template.TypeParameters!, arguments, span);
        specializedRoutines.Add(name, name);
        generatedRoutines.Add(Routine(template, bindings) with { Name = name, TypeParameters = null });
        return name;
    }

    private ClassDecl Class(ClassDecl item, IReadOnlyDictionary<string, string> bindings) => item with
    {
        BaseTypeName = OptionalType(item.BaseTypeName, item.Span, bindings),
        Interfaces = item.Interfaces.Select(name => TypeName(name, item.Span, bindings)).ToArray(),
        Members = item.Members.Select(member => Member(member, bindings)).ToArray()
    };

    private MemberDecl Member(MemberDecl item, IReadOnlyDictionary<string, string> bindings) => item switch
    {
        FieldDecl field => Field(field, bindings),
        PropertyDecl property => property with
        {
            TypeName = TypeName(property.TypeName, property.Span, bindings),
            Getter = property.Getter is null ? null : Statements(property.Getter, bindings),
            Setter = property.Setter is null ? null : Statements(property.Setter, bindings)
        },
        RoutineDecl routine => Routine(routine, bindings),
        _ => throw new InvalidOperationException($"Unhandled member {item.GetType().Name}.")
    };

    private FieldDecl Field(FieldDecl item, IReadOnlyDictionary<string, string> bindings) =>
        item with { TypeName = TypeName(item.TypeName, item.Span, bindings) };

    private RoutineDecl Routine(RoutineDecl item, IReadOnlyDictionary<string, string> bindings) => item with
    {
        Parameters = item.Parameters.Select(parameter => parameter with
            { TypeName = TypeName(parameter.TypeName, parameter.Span, bindings) }).ToArray(),
        ReturnType = OptionalType(item.ReturnType, item.Span, bindings),
        Body = Statements(item.Body, bindings)
    };

    private IReadOnlyList<Stmt> Statements(IReadOnlyList<Stmt> items, IReadOnlyDictionary<string, string> bindings) =>
        items.Select(item => Statement(item, bindings)).ToArray();

    private Stmt Statement(Stmt item, IReadOnlyDictionary<string, string> bindings) => item switch
    {
        DimStmt declaration => new DimStmt(declaration.Name, OptionalType(declaration.TypeName, declaration.Span, bindings),
            OptionalExpression(declaration.Initializer, bindings), declaration.Span),
        AssignStmt assignment => assignment with { Target = Expression(assignment.Target, bindings), Value = Expression(assignment.Value, bindings) },
        PrintStmt print => print with { Value = Expression(print.Value, bindings) },
        ExprStmt expression => expression with { Expression = Expression(expression.Expression, bindings) },
        ReturnStmt returned => returned with { Value = OptionalExpression(returned.Value, bindings) },
        IfStmt conditional => conditional with
        {
            Condition = Expression(conditional.Condition, bindings),
            Then = Statements(conditional.Then, bindings),
            Else = Statements(conditional.Else, bindings)
        },
        WhileStmt loop => loop with { Condition = Expression(loop.Condition, bindings), Body = Statements(loop.Body, bindings) },
        ForStmt loop => loop with
        {
            TypeName = OptionalType(loop.TypeName, loop.Span, bindings),
            Start = Expression(loop.Start, bindings),
            End = Expression(loop.End, bindings),
            Step = OptionalExpression(loop.Step, bindings),
            Body = Statements(loop.Body, bindings)
        },
        ThrowStmt thrown => thrown with { Value = OptionalExpression(thrown.Value, bindings) },
        TryStmt attempt => attempt with
        {
            Body = Statements(attempt.Body, bindings),
            Catch = attempt.Catch is null ? null : attempt.Catch with { Body = Statements(attempt.Catch.Body, bindings) },
            Finally = attempt.Finally is null ? null : attempt.Finally with { Body = Statements(attempt.Finally.Body, bindings) }
        },
        _ => throw new InvalidOperationException($"Unhandled statement {item.GetType().Name}.")
    };

    private IReadOnlyList<Expr> Expressions(IReadOnlyList<Expr> items, IReadOnlyDictionary<string, string> bindings) =>
        items.Select(item => Expression(item, bindings)).ToArray();

    private Expr? OptionalExpression(Expr? item, IReadOnlyDictionary<string, string> bindings) =>
        item is null ? null : Expression(item, bindings);

    private Expr Expression(Expr item, IReadOnlyDictionary<string, string> bindings) => item switch
    {
        LiteralExpr or NameExpr or BaseExpr or BuiltinNameExpr => item,
        MemberExpr member => new MemberExpr(Expression(member.Receiver, bindings), member.Name, member.Span),
        IndexExpr index => index with { Receiver = Expression(index.Receiver, bindings), Index = Expression(index.Index, bindings) },
        CallExpr call => Call(call, bindings),
        NewExpr creation => creation with
        {
            TypeName = TypeName(creation.TypeName, creation.Span, bindings),
            Arguments = Expressions(creation.Arguments, bindings)
        },
        NewArrayExpr creation => creation with
        {
            ElementType = TypeName(creation.ElementType, creation.Span, bindings),
            Length = Expression(creation.Length, bindings)
        },
        CastExpr cast => cast with { Value = Expression(cast.Value, bindings), TypeName = TypeName(cast.TypeName, cast.Span, bindings) },
        UnaryExpr unary => unary with { Operand = Expression(unary.Operand, bindings) },
        BinaryExpr binary => binary with { Left = Expression(binary.Left, bindings), Right = Expression(binary.Right, bindings) },
        _ => throw new InvalidOperationException($"Unhandled expression {item.GetType().Name}.")
    };

    private CallExpr Call(CallExpr call, IReadOnlyDictionary<string, string> bindings)
    {
        Expr callee = Expression(call.Callee, bindings);
        if (call.TypeArguments is not null)
        {
            if (callee is not NameExpr name || !genericRoutines.TryGetValue(name.Name, out var template))
                throw Error(call.Span, "Explicit generic arguments require a generic standalone routine.");
            var arguments = call.TypeArguments.Select(argument => TypeName(argument, call.Span, bindings, strict: true)).ToArray();
            callee = name with { Name = InstantiateRoutine(template, arguments, call.Span) };
        }
        else if (callee is NameExpr name && genericRoutines.ContainsKey(name.Name))
            throw Error(call.Span, $"Generic routine '{name.Name}' requires explicit type arguments.");
        return new CallExpr(callee, Expressions(call.Arguments, bindings), call.Span);
    }
}
