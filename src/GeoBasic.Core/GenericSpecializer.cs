namespace GeoBasic.Core;

/// <summary>Instantiates generic declarations referenced by each closed program.</summary>
internal sealed class GenericSpecializer
{
    private const int MaxSpecializations = 512;
    private const int MaxTypeNameLength = 8192;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] BuiltinTypes =
        ["Integer", "Double", "Boolean", "String", "DateTime", "Duration", "CsvTable", "JsonValue", "Exception", "Integer?", "List", "Dictionary", "KeyValuePair"];
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>(Names);

    private readonly ProgramSyntax program;
    private readonly Dictionary<string, string> typeNames = new(Names);
    private readonly Dictionary<string, ClassDecl> genericClasses = new(Names);
    private readonly Dictionary<string, RoutineDecl> genericRoutines = new(Names);
    private readonly Dictionary<string, string> specializedClasses = new(Names);
    private readonly Dictionary<string, string> specializedRoutines = new(Names);
    private readonly List<ClassDecl> generatedClasses = [];
    private readonly List<RoutineDecl> generatedRoutines = [];
    private sealed record MethodTemplate(RoutineDecl Routine, IReadOnlyDictionary<string, string> ClassBindings);
    private readonly Dictionary<string, Dictionary<string, MethodTemplate>> methodTemplates = new(Names);
    private readonly Dictionary<string, List<RoutineDecl>> generatedMethods = new(Names);
    private sealed class ExpansionPending : Exception;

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
        // Check using the real type checker. When it discovers an inferred call or a
        // generic method call, the call is rewritten and its closed declaration is added.
        // Restart with the enlarged program so the checker sees the new declaration.
        while (true)
        {
            var closed = program with
            {
                Classes = classes.Concat(generatedClasses).Select(AttachMethods).ToArray(),
                Routines = routines.Concat(generatedRoutines).ToArray(),
                Records = records,
                Interfaces = interfaces,
                Statements = statements
            };
            ValidateMethodInheritance(closed.Classes);
            try
            {
                TypeChecker.CheckSpecializing(closed, this);
                return closed;
            }
            catch (ExpansionPending) { }
        }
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
            if (Names.Equals(definition, "List") || Names.Equals(definition, "Dictionary") || Names.Equals(definition, "KeyValuePair"))
            {
                var builtin = Names.Equals(definition, "List") ? "List" : Names.Equals(definition, "Dictionary") ? "Dictionary" : "KeyValuePair";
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
            if (!typeNames.TryGetValue(name, out var canonical) || Names.Equals(name, "List") || Names.Equals(name, "Dictionary") || Names.Equals(name, "KeyValuePair"))
                throw Error(span, $"Unknown or incomplete type '{name}'.");
            return canonical;
        }
        return name;
    }

    private string? OptionalType(string? name, SourceSpan span, IReadOnlyDictionary<string, string> bindings) =>
        name is null ? null : TypeName(name, span, bindings);

    private void CheckLimit(string name, SourceSpan span)
    {
        if (name.Length > MaxTypeNameLength || specializedClasses.Count + specializedRoutines.Count + generatedMethods.Values.Sum(methods => methods.Count) >= MaxSpecializations)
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
        generatedClasses.Add(Class(template, bindings, name) with { TypeParameters = null });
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

    private ClassDecl Class(ClassDecl item, IReadOnlyDictionary<string, string> bindings, string? closedName = null)
    {
        var templates = new Dictionary<string, MethodTemplate>(Names);
        var names = new HashSet<string>(Names);
        string owner = closedName ?? item.Name;
        foreach (var member in item.Members)
        {
            if (!names.Add(member.Name))
                throw Error(member.Span, $"Member '{member.Name}' is already declared in class '{owner}'.");
            if (member is RoutineDecl { TypeParameters: not null } method)
            {
                if (method.VirtualKind != VirtualKind.None || Names.Equals(method.Name, "New"))
                    throw Error(method.Span, "A generic method must be non-virtual and cannot be a constructor.");
                templates.Add(method.Name, new MethodTemplate(method, bindings));
            }
        }
        methodTemplates.Add(owner, templates);
        return item with
        {
            Name = owner,
            BaseTypeName = OptionalType(item.BaseTypeName, item.Span, bindings),
            Interfaces = item.Interfaces.Select(name => TypeName(name, item.Span, bindings)).ToArray(),
            Members = item.Members.Where(member => member is not RoutineDecl { TypeParameters: not null })
                .Select(member => Member(member, bindings)).ToArray()
        };
    }

    private ClassDecl AttachMethods(ClassDecl declaration) => generatedMethods.TryGetValue(declaration.Name, out var methods)
        ? declaration with { Members = declaration.Members.Concat(methods).ToArray() }
        : declaration;

    private void ValidateMethodInheritance(IReadOnlyList<ClassDecl> classes)
    {
        var byName = new Dictionary<string, ClassDecl>(Names);
        foreach (var declaration in classes)
            byName.TryAdd(declaration.Name, declaration);
        foreach (var declaration in classes)
        {
            if (!methodTemplates.TryGetValue(declaration.Name, out var own))
                continue;
            var seen = new HashSet<string>(Names) { declaration.Name };
            string? baseName = declaration.BaseTypeName;
            while (baseName is not null && seen.Add(baseName) && byName.TryGetValue(baseName, out var parent))
            {
                var inherited = methodTemplates[parent.Name];
                foreach (var method in own.Values)
                {
                    string name = method.Routine.Name;
                    if (inherited.ContainsKey(name) || parent.Members.Any(member => Names.Equals(member.Name, name)))
                        throw Error(method.Routine.Span, $"Generic method '{name}' would hide an inherited member.");
                }
                foreach (var member in declaration.Members)
                    if (inherited.ContainsKey(member.Name))
                        throw Error(member.Span, $"Member '{member.Name}' would hide an inherited generic method.");
                baseName = parent.BaseTypeName;
            }
        }
    }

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
        ForEachStmt loop => loop with
        {
            TypeName = OptionalType(loop.TypeName, loop.Span, bindings),
            Collection = Expression(loop.Collection, bindings),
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
            TypeName = genericClasses.ContainsKey(creation.TypeName) && !bindings.ContainsKey(creation.TypeName)
                ? creation.TypeName : TypeName(creation.TypeName, creation.Span, bindings),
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
        var types = call.TypeArguments?.Select(argument => TypeName(argument, call.Span, bindings, strict: true)).ToArray();
        if (types is not null && callee is NameExpr name && genericRoutines.TryGetValue(name.Name, out var template))
        {
            callee = name with { Name = InstantiateRoutine(template, types, call.Span) };
            types = null;
        }
        return new CallExpr(callee, Expressions(call.Arguments, bindings), call.Span) { TypeArguments = types };
    }

    internal bool HasRoutine(string name) => genericRoutines.ContainsKey(name);
    internal bool HasClass(string name) => genericClasses.ContainsKey(name);
    internal bool HasMethod(string owner, string name) => methodTemplates.TryGetValue(owner, out var methods) && methods.ContainsKey(name);

    internal void SpecializeRoutineCall(CallExpr call, string routineName, IReadOnlyList<string> actualTypes,
        bool receiverSyntax = false)
    {
        var template = genericRoutines[routineName];
        var types = CallTypes(template, call.TypeArguments, actualTypes, Empty, call.Span);
        bool pending = !specializedRoutines.ContainsKey(GenericTypeNames.Format(template.Name, types));
        string specialized = InstantiateRoutine(template, types, call.Span);
        if (receiverSyntax)
        {
            var member = (MemberExpr)call.Callee;
            // Keep the local identifier; the ordinary receiver binding qualifies it in the calling module.
            string prefix = routineName[..(routineName.Length - member.Name.Length)];
            call.Callee = member with { Name = specialized[prefix.Length..] };
        }
        else
        {
            call.Callee = ((NameExpr)call.Callee) with { Name = specialized };
        }
        call.TypeArguments = null;
        if (pending)
            throw new ExpansionPending();
    }

    internal void SpecializeMethodCall(CallExpr call, string owner, IReadOnlyList<string> actualTypes)
    {
        var member = (MemberExpr)call.Callee;
        var template = methodTemplates[owner][member.Name];
        var types = CallTypes(template.Routine, call.TypeArguments, actualTypes, template.ClassBindings, call.Span);
        string name = GenericTypeNames.Format(template.Routine.Name, types);
        if (!generatedMethods.TryGetValue(owner, out var methods))
            generatedMethods.Add(owner, methods = []);
        bool pending = !methods.Any(method => Names.Equals(method.Name, name));
        if (pending)
        {
            CheckLimit(owner + "." + name, call.Span);
            var combined = new Dictionary<string, string>(template.ClassBindings, Names);
            foreach (var pair in Bind(template.Routine.Name, template.Routine.TypeParameters!, types, call.Span))
                combined.Add(pair.Key, pair.Value);
            methods.Add(Routine(template.Routine, combined) with { Name = name, TypeParameters = null });
        }
        call.Callee = member with { Name = name };
        call.TypeArguments = null;
        if (pending)
            throw new ExpansionPending();
    }

    internal void SpecializeCreation(NewExpr creation, IReadOnlyList<string> actualTypes)
    {
        var template = genericClasses[creation.TypeName];
        var constructor = template.Members.OfType<RoutineDecl>().FirstOrDefault(method => Names.Equals(method.Name, "New"));
        var parameters = constructor?.Parameters ?? [];
        var arguments = Infer(template.Name, template.TypeParameters!, parameters, actualTypes, Empty, creation.Span);
        bool pending = !specializedClasses.ContainsKey(GenericTypeNames.Format(template.Name, arguments));
        creation.TypeName = InstantiateClass(template, arguments, creation.Span);
        if (pending)
            throw new ExpansionPending();
    }

    private IReadOnlyList<string> CallTypes(RoutineDecl template, IReadOnlyList<string>? explicitTypes,
        IReadOnlyList<string> actualTypes, IReadOnlyDictionary<string, string> outerBindings, SourceSpan span) =>
        explicitTypes ?? Infer(template.Name, template.TypeParameters!, template.Parameters, actualTypes, outerBindings, span);

    private IReadOnlyList<string> Infer(string name, IReadOnlyList<string> parameters,
        IReadOnlyList<Parameter> formals, IReadOnlyList<string> actualTypes,
        IReadOnlyDictionary<string, string> outerBindings, SourceSpan span)
    {
        if (formals.Count != actualTypes.Count)
            throw Error(span, $"'{name}' expects {formals.Count} arguments, but received {actualTypes.Count}.");
        var inferred = new Dictionary<string, string>(Names);
        for (int i = 0; i < formals.Count; i++)
            Match(formals[i].TypeName, actualTypes[i]);
        var result = new List<string>(parameters.Count);
        foreach (string parameter in parameters)
        {
            if (!inferred.TryGetValue(parameter, out var type))
                throw Error(span, $"Cannot infer type argument '{parameter}' of '{name}'. Specify explicit type arguments.");
            result.Add(TypeName(type, span, Empty, strict: true));
        }
        return result;

        void Match(string formal, string actual)
        {
            if (Names.Equals(actual, "Nothing"))
                return;
            if (outerBindings.TryGetValue(formal, out _))
                return;
            if (parameters.Contains(formal, Names))
            {
                if (inferred.TryGetValue(formal, out var existing) && !Names.Equals(existing, actual))
                    throw Error(span, $"Conflicting inferred types '{existing}' and '{actual}' for '{formal}' of '{name}'. Specify explicit type arguments.");
                inferred[formal] = actual;
                return;
            }
            if (formal.EndsWith("[]", StringComparison.Ordinal) && actual.EndsWith("[]", StringComparison.Ordinal))
                Match(formal[..^2], actual[..^2]);
            else if (formal.EndsWith('?'))
                Match(formal[..^1], actual.EndsWith('?') ? actual[..^1] : actual);
            else if (GenericTypeNames.TryParse(formal, out var formalName, out var formalArguments) &&
                     GenericTypeNames.TryParse(actual, out var actualName, out var actualArguments) &&
                     Names.Equals(formalName, actualName) && formalArguments.Count == actualArguments.Count)
                for (int i = 0; i < formalArguments.Count; i++)
                    Match(formalArguments[i], actualArguments[i]);
        }
    }
}
