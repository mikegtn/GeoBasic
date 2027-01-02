namespace GeoBasic.Core;

/// <summary>Instantiates generic declarations referenced by each closed program.</summary>
internal sealed class GenericSpecializer
{
    private const int MaxSpecializations = 512;
    private const int MaxTypeNameLength = 8192;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] BuiltinTypes =
        ["Integer", "Double", "Decimal", "Decimal?", "Boolean", "String", "String?", "DateTime", "Duration", "CsvTable", "DataSnapshot", "DataCursor", "JsonValue", "Exception", "HttpResponse", PatternLibrary.MatchResultType, "Integer?", "List", "Dictionary", "KeyValuePair", ApiType.Name, .. McpBindings.TypeNames, .. InferenceBindings.TypeNames, .. MapBindings.TypeNames, .. UiBindings.TypeNames, .. DatabaseBindings.TypeNames];
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>(Names);

    private readonly ProgramSyntax program;
    private readonly Dictionary<string, string> typeNames = new(Names);
    private readonly Dictionary<string, ClassDecl> genericClasses = new(Names);
    private readonly Dictionary<string, InterfaceDecl> genericInterfaces = new(Names);
    private readonly Dictionary<string, RoutineDecl> genericRoutines = new(Names);
    private readonly Dictionary<string, string> specializedClasses = new(Names);
    private readonly Dictionary<string, string> specializedInterfaces = new(Names);
    private readonly Dictionary<string, string> specializedRoutines = new(Names);
    private readonly List<ClassDecl> generatedClasses = [];
    private readonly List<InterfaceDecl> generatedInterfaces = [];
    private readonly List<RoutineDecl> generatedRoutines = [];
    private sealed class MethodTemplate(string owner, RoutineDecl routine, IReadOnlyDictionary<string, string> bindings)
    {
        public string Owner { get; } = owner;
        public RoutineDecl Routine { get; } = routine;
        public IReadOnlyDictionary<string, string> ClassBindings { get; } = bindings;
    }
    private sealed record MethodRequest(MethodTemplate Template, IReadOnlyList<string> Arguments, SourceSpan Span);
    private sealed record ConstraintCheck(string Argument, IReadOnlyList<string> Requirements, SourceSpan Span);
    private readonly List<MethodRequest> methodRequests = [];
    private readonly Dictionary<MethodTemplate, HashSet<MethodTemplate>> methodGraph = [];
    private readonly List<ConstraintCheck> constraintChecks = [];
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
        {
            typeNames.TryAdd(declaration.Name, declaration.Name);
            if (declaration.TypeParameters is not null && !genericInterfaces.TryAdd(declaration.Name, declaration))
                throw Error(declaration.Span, $"Duplicate generic interface '{declaration.Name}'.");
        }
        foreach (var routine in program.Routines)
            if (routine.TypeParameters is not null && !genericRoutines.TryAdd(routine.Name, routine))
                throw Error(routine.Span, $"Duplicate generic routine '{routine.Name}'.");

        // Templates disappear after instantiation, so validate their names before lowering.
        var typeDeclarations = program.Classes.Select(item => (item.Name, item.Span))
            .Concat(program.Records.Select(item => (item.Name, item.Span)))
            .Concat(program.Enums.Select(item => (item.Name, item.Span)))
            .Concat(program.Interfaces.Select(item => (item.Name, item.Span)));
        foreach (var (name, span) in typeDeclarations)
            if ((genericClasses.ContainsKey(name) || genericInterfaces.ContainsKey(name)) && (BuiltinTypes.Contains(name, Names) ||
                typeDeclarations.Count(item => Names.Equals(item.Name, name)) != 1))
                throw Error(span, $"Duplicate or reserved generic type '{name}'.");
        foreach (var routine in program.Routines)
            if (genericRoutines.ContainsKey(routine.Name) &&
                program.Routines.Count(item => Names.Equals(item.Name, routine.Name)) != 1)
                throw Error(routine.Span, $"Duplicate generic routine '{routine.Name}'.");
        foreach (var item in program.Classes)
        {
            ValidateConstraintNames(item.TypeParameters, item.TypeConstraints, item.Span);
            foreach (var method in item.Members.OfType<RoutineDecl>())
                ValidateConstraintNames(method.TypeParameters, method.TypeConstraints, method.Span, item.TypeParameters);
        }
        foreach (var item in program.Interfaces)
        {
            ValidateConstraintNames(item.TypeParameters, item.TypeConstraints, item.Span);
            foreach (var method in item.Members.OfType<RoutineDecl>())
                ValidateConstraintNames(method.TypeParameters, method.TypeConstraints, method.Span, item.TypeParameters);
        }
        foreach (var item in program.Routines)
            ValidateConstraintNames(item.TypeParameters, item.TypeConstraints, item.Span);
    }

    public static ProgramSyntax Expand(ProgramSyntax program) => new GenericSpecializer(ApiType.Include(program)).Expand();

    public static bool IsSpecialization(string name) => name.Contains("(Of ", StringComparison.OrdinalIgnoreCase);

    private ProgramSyntax Expand()
    {
        ValidateOpenContracts();
        var classes = program.Classes.Where(item => item.TypeParameters is null).Select(item => Class(item, Empty)).ToArray();
        var routines = program.Routines.Where(item => item.TypeParameters is null).Select(item => Routine(item, Empty)).ToArray();
        var records = program.Records.Select(item => item with
        {
            Fields = item.Fields.Select(field => Field(field, Empty)).ToArray()
        }).ToArray();
        var interfaces = program.Interfaces.Where(item => item.TypeParameters is null)
            .Select(item => Interface(item, Empty)).ToArray();
        var statements = Statements(program.Statements, Empty);
        // Check using the real type checker. When it discovers an inferred call or a
        // generic method call, the call is rewritten and its closed declaration is added.
        // Restart with the enlarged program so the checker sees the new declaration.
        while (true)
        {
            var closed = program with
            {
                Classes = classes.Concat(generatedClasses).ToArray(),
                Routines = routines.Concat(generatedRoutines).ToArray(),
                Records = records,
                Interfaces = interfaces.Concat(generatedInterfaces).ToArray(),
                Statements = statements
            };
            ValidateMethodInheritance(closed);
            int declarationCount = generatedClasses.Count + generatedInterfaces.Count + generatedRoutines.Count;
            foreach (var request in methodRequests)
                PropagateMethod(request);
            if (declarationCount != generatedClasses.Count + generatedInterfaces.Count + generatedRoutines.Count)
                continue;
            closed = closed with
            {
                Classes = closed.Classes.Select(AttachMethods).ToArray(),
                Interfaces = closed.Interfaces.Select(AttachMethods).ToArray()
            };
            foreach (var check in constraintChecks)
                GenericConstraints.Validate(closed, check.Argument, check.Requirements, check.Span);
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
            if (genericClasses.TryGetValue(definition, out var template))
                return InstantiateClass(template, concrete, span);
            if (genericInterfaces.TryGetValue(definition, out var contract))
                return InstantiateInterface(contract, concrete, span);
            throw Error(span, $"Unknown generic class or interface '{definition}'.");
        }

        if (genericClasses.ContainsKey(name))
            throw Error(span, $"Generic class '{name}' requires explicit type arguments.");
        if (genericInterfaces.ContainsKey(name))
            throw Error(span, $"Generic interface '{name}' requires explicit type arguments.");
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
        if (name.Length > MaxTypeNameLength || specializedClasses.Count + specializedInterfaces.Count + specializedRoutines.Count + generatedMethods.Values.Sum(methods => methods.Count) >= MaxSpecializations)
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
        AddConstraintChecks(template.TypeConstraints, bindings, span);
        generatedClasses.Add(Class(template, bindings, name) with { TypeParameters = null, TypeConstraints = null });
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
        AddConstraintChecks(template.TypeConstraints, bindings, span);
        generatedRoutines.Add(Routine(template, bindings) with { Name = name, TypeParameters = null, TypeConstraints = null });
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
                if (Names.Equals(method.Name, "New"))
                    throw Error(method.Span, "A constructor cannot independently declare generic type parameters.");
                templates.Add(method.Name, new MethodTemplate(owner, method, bindings));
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

    private string InstantiateInterface(InterfaceDecl template, IReadOnlyList<string> arguments, SourceSpan span)
    {
        string name = GenericTypeNames.Format(template.Name, arguments);
        if (specializedInterfaces.TryGetValue(name, out var prior))
            return prior;
        CheckLimit(name, span);
        var bindings = Bind(template.Name, template.TypeParameters!, arguments, span);
        specializedInterfaces.Add(name, name);
        AddConstraintChecks(template.TypeConstraints, bindings, span);
        generatedInterfaces.Add(Interface(template, bindings, name) with { TypeParameters = null, TypeConstraints = null });
        return name;
    }

    private InterfaceDecl Interface(InterfaceDecl declaration, IReadOnlyDictionary<string, string> bindings, string? closedName = null)
    {
        string owner = closedName ?? declaration.Name;
        var templates = new Dictionary<string, MethodTemplate>(Names);
        var names = new HashSet<string>(Names);
        foreach (var member in declaration.Members)
        {
            if (!names.Add(member.Name))
                throw Error(member.Span, $"Member '{member.Name}' is already declared in interface '{owner}'.");
            if (member is RoutineDecl { TypeParameters: not null } method)
            {
                if (method.Access != Access.Public || method.VirtualKind != VirtualKind.None || method.Body.Count != 0)
                    throw Error(method.Span, "A generic interface method must be a public signature without a body.");
                templates.Add(method.Name, new MethodTemplate(owner, method, bindings));
            }
        }
        methodTemplates.Add(owner, templates);
        return declaration with
        {
            Name = owner,
            BaseInterfaces = declaration.BaseInterfaces.Select(name => TypeName(name, declaration.Span, bindings)).ToArray(),
            Members = declaration.Members.Where(member => member is not RoutineDecl { TypeParameters: not null })
                .Select(member => Member(member, bindings)).ToArray()
        };
    }

    private InterfaceDecl AttachMethods(InterfaceDecl declaration) => generatedMethods.TryGetValue(declaration.Name, out var methods)
        ? declaration with { Members = declaration.Members.Concat(methods).ToArray() }
        : declaration;

    private static bool IsConstraintMarker(string type) =>
        Names.Equals(type, "Class") || Names.Equals(type, "Structure") || Names.Equals(type, "New");

    private static IReadOnlyList<string> Requirements(IReadOnlyDictionary<string, IReadOnlyList<string>>? constraints, string parameter) =>
        constraints?.FirstOrDefault(pair => Names.Equals(pair.Key, parameter)).Value ?? [];

    private void AddConstraintChecks(IReadOnlyDictionary<string, IReadOnlyList<string>>? constraints,
        IReadOnlyDictionary<string, string> bindings, SourceSpan span)
    {
        if (constraints is null)
            return;
        foreach (var (parameter, requirements) in constraints)
        {
            if (!bindings.TryGetValue(parameter, out string? argument))
                throw Error(span, $"Constraint for unknown type parameter '{parameter}'.");
            var resolved = requirements.Select(requirement => IsConstraintMarker(requirement) ? requirement :
                TypeName(requirement, span, bindings, strict: true)).ToArray();
            constraintChecks.Add(new ConstraintCheck(argument, resolved, span));
        }
    }

    private void ValidateConstraintNames(IReadOnlyList<string>? parameters,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? constraints, SourceSpan span,
        IReadOnlyList<string>? outerParameters = null)
    {
        if (constraints is null)
            return;
        var available = new HashSet<string>(outerParameters ?? [], Names);
        available.UnionWith(parameters ?? []);
        foreach (var (parameter, requirements) in constraints)
        {
            if (parameters is null || !parameters.Contains(parameter, Names))
                throw Error(span, $"Constraint for unknown type parameter '{parameter}'.");
            foreach (string requirement in requirements)
                if (!IsConstraintMarker(requirement))
                    ValidateType(requirement);
        }

        void ValidateType(string type)
        {
            if (type.EndsWith("[]", StringComparison.Ordinal))
                ValidateType(type[..^2]);
            else if (type.EndsWith('?'))
                ValidateType(type[..^1]);
            else if (GenericTypeNames.TryParse(type, out var definition, out var arguments))
            {
                int arity = Names.Equals(definition, "List") ? 1 :
                    Names.Equals(definition, "Dictionary") || Names.Equals(definition, "KeyValuePair") ? 2 :
                    genericClasses.TryGetValue(definition, out var cls) ? cls.TypeParameters!.Count :
                    genericInterfaces.TryGetValue(definition, out var contract) ? contract.TypeParameters!.Count : -1;
                if (arity != arguments.Count)
                    throw Error(span, $"Invalid generic constraint type '{type}'.");
                foreach (string argument in arguments)
                    ValidateType(argument);
            }
            else if (!available.Contains(type) &&
                (!typeNames.ContainsKey(type) || genericClasses.ContainsKey(type) || genericInterfaces.ContainsKey(type) ||
                    Names.Equals(type, "List") || Names.Equals(type, "Dictionary") || Names.Equals(type, "KeyValuePair")))
                throw Error(span, $"Unknown or incomplete constraint type '{type}'.");
        }
    }

    // Validate relationships between template signatures even when an open generic type
    // is never instantiated. Use symbolic type arguments solely for structural comparison;
    // they never enter the executable program or the concrete constraint checker.
    private void ValidateOpenContracts()
    {
        if (genericClasses.Count == 0 && genericInterfaces.Count == 0)
            return;

        var sourceClasses = program.Classes.GroupBy(item => item.Name, Names)
            .ToDictionary(group => group.Key, group => group.First(), Names);
        var sourceInterfaces = program.Interfaces.GroupBy(item => item.Name, Names)
            .ToDictionary(group => group.Key, group => group.First(), Names);
        var classes = new Dictionary<string, ClassDecl>(Names);
        var interfaces = new Dictionary<string, InterfaceDecl>(Names);
        var pending = new Queue<(string Type, bool IsInterface)>();

        foreach (var item in genericClasses.Values)
            pending.Enqueue((SymbolicName(item.Name, item.TypeParameters!), false));
        foreach (var item in genericInterfaces.Values)
            pending.Enqueue((SymbolicName(item.Name, item.TypeParameters!), true));

        try
        {
            while (pending.TryDequeue(out var current))
            {
                string type = current.Type;
                if (classes.ContainsKey(type) || interfaces.ContainsKey(type))
                    continue;
                if (type.Length > MaxTypeNameLength ||
                    classes.Count + interfaces.Count > MaxSpecializations + sourceClasses.Count + sourceInterfaces.Count)
                    throw Error(program.Span, "Generic inheritance specialization limit exceeded.");
                GenericTypeNames.TryParse(type, out var definition, out var arguments);
                if (current.IsInterface)
                {
                    if (!sourceInterfaces.TryGetValue(definition, out var source))
                        throw Error(program.Span, $"Unknown base interface '{definition}'.");
                    var bindings = Bind(definition, source.TypeParameters ?? [], arguments, source.Span);
                    var members = OpenMembers(type, source.Members, bindings);
                    var parents = source.BaseInterfaces.Select(parent => Substitute(parent, bindings)).ToArray();
                    interfaces.Add(type, source with { Name = type, Members = members, BaseInterfaces = parents });
                    foreach (var parent in parents)
                        pending.Enqueue((parent, true));
                }
                else
                {
                    if (!sourceClasses.TryGetValue(definition, out var source))
                        throw Error(program.Span, $"Unknown base class '{definition}'.");
                    var bindings = Bind(definition, source.TypeParameters ?? [], arguments, source.Span);
                    var members = OpenMembers(type, source.Members, bindings);
                    string? parent = source.BaseTypeName is null ? null : Substitute(source.BaseTypeName, bindings);
                    var contracts = source.Interfaces.Select(name => Substitute(name, bindings)).ToArray();
                    classes.Add(type, source with { Name = type, Members = members, BaseTypeName = parent, Interfaces = contracts });
                    if (parent is not null)
                        pending.Enqueue((parent, false));
                    foreach (var contract in contracts)
                        pending.Enqueue((contract, true));
                }
            }

            ValidateMethodInheritance(program with
            {
                Classes = classes.Values.ToArray(),
                Interfaces = interfaces.Values.ToArray()
            });
        }
        catch (BasicException error)
        {
            string message = System.Text.RegularExpressions.Regex.Replace(error.Message, @"\$open[0-9]+_", "");
            throw new BasicException(error.Span, message);
        }
        finally
        {
            methodTemplates.Clear();
            methodGraph.Clear();
        }

        static string SymbolicName(string name, IReadOnlyList<string> parameters) =>
            GenericTypeNames.Format(name, parameters.Select((parameter, index) =>
                "$open" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "_" + parameter));

        IReadOnlyList<MemberDecl> OpenMembers(string owner, IReadOnlyList<MemberDecl> members,
            IReadOnlyDictionary<string, string> bindings)
        {
            var templates = new Dictionary<string, MethodTemplate>(Names);
            var names = new HashSet<string>(Names);
            foreach (var member in members)
            {
                if (!names.Add(member.Name))
                    throw Error(member.Span, $"Member '{member.Name}' is already declared in '{owner}'.");
                if (member is RoutineDecl { TypeParameters: not null } routine)
                    templates.Add(member.Name, new MethodTemplate(owner, routine, bindings));
            }
            methodTemplates.Add(owner, templates);
            return members.Where(member => member is not RoutineDecl { TypeParameters: not null }).ToArray();
        }

        static string Substitute(string name, IReadOnlyDictionary<string, string> bindings)
        {
            if (bindings.TryGetValue(name, out var bound))
                return bound;
            if (name.EndsWith("[]", StringComparison.Ordinal))
                return Substitute(name[..^2], bindings) + "[]";
            if (name.EndsWith('?'))
                return Substitute(name[..^1], bindings) + "?";
            if (GenericTypeNames.TryParse(name, out var definition, out var arguments))
                return GenericTypeNames.Format(definition, arguments.Select(argument => Substitute(argument, bindings)));
            return name;
        }
    }

    private static string NormalizeType(string type, MethodTemplate template)
    {
        if (template.ClassBindings.TryGetValue(type, out var bound))
            return bound.ToUpperInvariant();
        var parameters = template.Routine.TypeParameters!;
        for (int i = 0; i < parameters.Count; i++)
            if (Names.Equals(parameters[i], type))
                return "$" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (type.EndsWith("[]", StringComparison.Ordinal))
            return NormalizeType(type[..^2], template) + "[]";
        if (type.EndsWith('?'))
            return NormalizeType(type[..^1], template) + "?";
        if (GenericTypeNames.TryParse(type, out var definition, out var arguments))
            return GenericTypeNames.Format(definition.ToUpperInvariant(), arguments.Select(argument => NormalizeType(argument, template)));
        return type.ToUpperInvariant();
    }

    private static bool MatchTemplates(MethodTemplate expected, MethodTemplate actual)
    {
        var left = expected.Routine;
        var right = actual.Routine;
        var leftParameters = left.TypeParameters!;
        var rightParameters = right.TypeParameters!;
        if (leftParameters.Count != rightParameters.Count || left.Parameters.Count != right.Parameters.Count ||
            (left.ReturnType is null) != (right.ReturnType is null))
            return false;
        if (left.ReturnType is not null && NormalizeType(left.ReturnType, expected) != NormalizeType(right.ReturnType!, actual))
            return false;
        if (!left.Parameters.Zip(right.Parameters).All(pair =>
            NormalizeType(pair.First.TypeName, expected) == NormalizeType(pair.Second.TypeName, actual)))
            return false;
        for (int i = 0; i < leftParameters.Count; i++)
        {
            var leftConstraints = Requirements(left.TypeConstraints, leftParameters[i])
                .Select(type => NormalizeType(type, expected)).ToHashSet(Names);
            if (!leftConstraints.SetEquals(Requirements(right.TypeConstraints, rightParameters[i]).Select(type => NormalizeType(type, actual))))
                return false;
        }
        return true;
    }

    private void Connect(MethodTemplate left, MethodTemplate right)
    {
        methodGraph[left].Add(right);
        methodGraph[right].Add(left);
    }

    private sealed record OpenMember(string Owner, MemberDecl Declaration, MethodTemplate? Template);

    // Validate template contracts even where no closed call has been made. The ordinary
    // checker then verifies their closed counterparts using the existing dispatch rules.
    private void ValidateMethodInheritance(ProgramSyntax closed)
    {
        var classes = new Dictionary<string, ClassDecl>(Names);
        foreach (var declaration in closed.Classes)
            classes.TryAdd(declaration.Name, declaration);
        var interfaces = new Dictionary<string, InterfaceDecl>(Names);
        foreach (var declaration in closed.Interfaces)
            interfaces.TryAdd(declaration.Name, declaration);

        methodGraph.Clear();
        foreach (var template in methodTemplates.Values.SelectMany(methods => methods.Values))
            methodGraph.Add(template, []);

        IEnumerable<OpenMember> Own(string owner, IReadOnlyList<MemberDecl> members) =>
            members.Select(member => new OpenMember(owner, member, null))
                .Concat(methodTemplates[owner].Values.Select(method => new OpenMember(owner, method.Routine, method)));

        IEnumerable<ClassDecl> ClassChain(ClassDecl start)
        {
            var seen = new HashSet<string>(Names);
            for (ClassDecl? current = start; current is not null && seen.Add(current.Name);
                current = current.BaseTypeName is { } parent ? classes.GetValueOrDefault(parent) : null)
                yield return current;
        }

        IEnumerable<InterfaceDecl> InterfaceChain(IEnumerable<string> roots)
        {
            var seen = new HashSet<string>(Names);
            var remaining = new Stack<string>(roots.Reverse());
            while (remaining.TryPop(out string? name))
            {
                if (!seen.Add(name) || !interfaces.TryGetValue(name, out var declaration))
                    continue;
                yield return declaration;
                foreach (var parent in declaration.BaseInterfaces.Reverse())
                    remaining.Push(parent);
            }
        }

        void CheckShared(OpenMember left, OpenMember right, SourceSpan span, string description)
        {
            if (left.Template is null && right.Template is null)
                return;
            if (left.Template is null || right.Template is null || !MatchTemplates(left.Template, right.Template))
                throw Error(span, $"{description} '{left.Declaration.Name}' must match generic signature and constraints.");
            Connect(left.Template, right.Template);
        }

        // Merge inherited interface signatures and connect matching generic contracts.
        foreach (var declaration in closed.Interfaces)
        {
            var inherited = new Dictionary<string, OpenMember>(Names);
            foreach (var ancestor in InterfaceChain([declaration.Name]))
                foreach (var member in Own(ancestor.Name, ancestor.Members))
                    if (inherited.TryGetValue(member.Declaration.Name, out var prior))
                        CheckShared(prior, member, declaration.Span, "Conflicting interface member");
                    else
                        inherited.Add(member.Declaration.Name, member);
        }

        foreach (var declaration in closed.Classes)
        {
            var chain = ClassChain(declaration).ToArray();
            var inherited = new Dictionary<string, OpenMember>(Names);
            foreach (var ancestor in chain.Skip(1))
                foreach (var member in Own(ancestor.Name, ancestor.Members))
                    if (!Names.Equals(member.Declaration.Name, "New"))
                        inherited.TryAdd(member.Declaration.Name, member);

            foreach (var member in Own(declaration.Name, declaration.Members))
            {
                var method = member.Declaration;
                inherited.TryGetValue(method.Name, out var prior);
                if (member.Template is null && prior?.Template is null)
                    continue;
                if (member.Template is not null && method.VirtualKind != VirtualKind.None && method.Access == Access.Private)
                    throw Error(method.Span, $"Private generic method '{method.Name}' cannot be abstract, overridable or override a member.");
                if (member.Template is not null && method.VirtualKind == VirtualKind.Abstract &&
                    (!declaration.IsAbstract || member.Template.Routine.Body.Count != 0))
                    throw Error(method.Span, $"Abstract generic method '{method.Name}' requires an abstract class and no body.");
                if (method.VirtualKind == VirtualKind.Overrides)
                {
                    if (prior is null || prior.Declaration.VirtualKind == VirtualKind.None)
                        throw Error(method.Span, $"Cannot override '{method.Name}': no overridable base member exists.");
                    if (prior.Declaration.Access != method.Access)
                        throw Error(method.Span, $"Override of generic method '{method.Name}' must match base member access.");
                    CheckShared(prior, member, method.Span, "Override of");
                }
                else if (prior is not null)
                    throw Error(method.Span, $"Member '{method.Name}' would hide an inherited {(prior.Template is not null ? "generic method" : "member")}; only an explicit override is permitted.");
            }

            var effective = new Dictionary<string, OpenMember>(Names);
            foreach (var ancestor in chain)
                foreach (var member in Own(ancestor.Name, ancestor.Members))
                    effective.TryAdd(member.Declaration.Name, member);

            if (!declaration.IsAbstract)
                foreach (var member in effective.Values)
                    if (member.Template is not null && member.Declaration.VirtualKind == VirtualKind.Abstract)
                        throw Error(declaration.Span, $"Class '{declaration.Name}' must implement abstract member '{member.Declaration.Name}'.");

            var required = new Dictionary<string, OpenMember>(Names);
            foreach (var contract in InterfaceChain(chain.SelectMany(item => item.Interfaces)))
                foreach (var member in Own(contract.Name, contract.Members))
                    if (required.TryGetValue(member.Declaration.Name, out var prior))
                        CheckShared(prior, member, declaration.Span, "Conflicting interface contracts for");
                    else
                        required.Add(member.Declaration.Name, member);

            foreach (var member in required.Values)
            {
                effective.TryGetValue(member.Declaration.Name, out var implementation);
                if (member.Template is null && implementation?.Template is null)
                    continue;
                if (implementation is null && declaration.IsAbstract)
                    continue;
                if (implementation is null || implementation.Declaration.Access != Access.Public ||
                    member.Template is null || implementation.Template is null ||
                    !MatchTemplates(member.Template, implementation.Template))
                    throw Error(declaration.Span, $"Class '{declaration.Name}' does not implement generic contract '{member.Declaration.Name}' of interface '{member.Owner}' with a matching public signature and constraints.");
                Connect(member.Template, implementation.Template);
            }
        }
    }

    private bool PropagateMethod(MethodRequest request)
    {
        bool pending = false;
        var visited = new HashSet<MethodTemplate>();
        var remaining = new Queue<MethodTemplate>();
        remaining.Enqueue(request.Template);
        while (remaining.TryDequeue(out var template))
        {
            if (!visited.Add(template))
                continue;
            pending |= InstantiateMethod(template, request.Arguments, request.Span);
            if (methodGraph.TryGetValue(template, out var neighbors))
                foreach (var neighbor in neighbors)
                    remaining.Enqueue(neighbor);
        }
        return pending;
    }

    private bool InstantiateMethod(MethodTemplate template, IReadOnlyList<string> types, SourceSpan span)
    {
        string name = GenericTypeNames.Format(template.Routine.Name, types);
        if (!generatedMethods.TryGetValue(template.Owner, out var methods))
            generatedMethods.Add(template.Owner, methods = []);
        if (methods.Any(method => Names.Equals(method.Name, name)))
            return false;

        CheckLimit(template.Owner + "." + name, span);
        var combined = new Dictionary<string, string>(template.ClassBindings, Names);
        foreach (var pair in Bind(template.Routine.Name, template.Routine.TypeParameters!, types, span))
            combined.Add(pair.Key, pair.Value);
        AddConstraintChecks(template.Routine.TypeConstraints, combined, span);
        methods.Add(Routine(template.Routine, combined) with { Name = name, TypeParameters = null, TypeConstraints = null });
        return true;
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
        AsyncStmt async => async with
        {
            Sender = Expression(async.Sender, bindings),
            ResultType = TypeName(async.ResultType, async.Span, bindings),
            Handler = Expression(async.Handler, bindings),
            Timeout = async.Timeout is null ? null : Expression(async.Timeout, bindings)
        },
        ThrowStmt thrown => thrown with { Value = OptionalExpression(thrown.Value, bindings) },
        TryStmt attempt => attempt with
        {
            Body = Statements(attempt.Body, bindings),
            Catch = attempt.Catch is null ? null : attempt.Catch with { Body = Statements(attempt.Catch.Body, bindings) },
            Finally = attempt.Finally is null ? null : attempt.Finally with { Body = Statements(attempt.Finally.Body, bindings) }
        },
        TransactionStmt transaction => transaction with { Body = Statements(transaction.Body, bindings) },
        ExitStmt or ContinueStmt => item,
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
        var request = new MethodRequest(template, types, call.Span);
        methodRequests.Add(request);
        bool pending = PropagateMethod(request);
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
