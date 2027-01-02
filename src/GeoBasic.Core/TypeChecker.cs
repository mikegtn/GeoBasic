namespace GeoBasic.Core;

/// <summary>Validates a complete program before any user code can execute.</summary>
public static class TypeChecker
{
    public static void Check(ProgramSyntax program) => new Checker(ApiType.Include(program)).Check();

    internal static void CheckSpecializing(ProgramSyntax program, GenericSpecializer specializer) =>
        new Checker(program, specializer).Check();

    internal static IReadOnlySet<string> CheckAndCollectBuiltins(ProgramSyntax program)
    {
        var checker = new Checker(program);
        checker.Check();
        return checker.UsedBuiltins;
    }

    private const string IntegerType = "Integer";
    private const string NullableIntegerType = "Integer?";
    private const string DoubleType = "Double";
    private const string DecimalType = "Decimal";
    private const string NullableDecimalType = "Decimal?";
    private const string BooleanType = "Boolean";
    private const string StringType = "String";
    private const string NullableStringType = "String?";
    private const string DateTimeType = "DateTime";
    private const string DurationType = "Duration";
    private const string CsvTableType = "CsvTable";
    private const string DataSnapshotType = "DataSnapshot";
    private const string DataCursorType = "DataCursor";
    private const string JsonValueType = "JsonValue";
    private const string ExceptionType = "Exception";
    private const string HttpResponseType = "HttpResponse";
    private const string NothingType = "Nothing";
    private const string VoidType = "Void";

    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] BuiltinTypes = [IntegerType, NullableIntegerType, DoubleType, DecimalType, NullableDecimalType, BooleanType, StringType, NullableStringType, DateTimeType, DurationType, CsvTableType, DataSnapshotType, DataCursorType, JsonValueType, ExceptionType, HttpResponseType, PatternLibrary.MatchResultType, .. McpBindings.TypeNames, .. InferenceBindings.TypeNames, .. MapBindings.TypeNames, .. UiBindings.TypeNames, .. DatabaseBindings.TypeNames];
    private static bool NameIs(string left, string right) => Names.Equals(left, right);
    private static bool IsNumeric(string type) => type is IntegerType or DoubleType or DecimalType;
    private static bool CanCombineNumbers(string left, string right) =>
        IsNumeric(left) && IsNumeric(right) && (left == right || left == IntegerType || right == IntegerType);
    private static bool IsArray(string type) => type.EndsWith("[]", StringComparison.Ordinal);
    private static bool IsCollectionDefinition(string name) => NameIs(name, "List") || NameIs(name, "Dictionary");

    private static bool TryCollectionType(string typeName, out string name, out IReadOnlyList<string> arguments) =>
        GenericTypeNames.TryParse(typeName, out name, out arguments) && IsCollectionDefinition(name);

    private static bool TryPairType(string typeName, out IReadOnlyList<string> arguments) =>
        GenericTypeNames.TryParse(typeName, out var name, out arguments) && NameIs(name, "KeyValuePair");

    private sealed record CollectionMethod(string ReturnType, params string[] Parameters);

    private static CollectionMethod? FindCollectionMethod(string receiverType, string member)
    {
        if (!TryCollectionType(receiverType, out var name, out var arguments))
            return null;

        var operation = member.ToUpperInvariant();
        if (NameIs(name, "List"))
        {
            var element = arguments[0];
            return operation switch
            {
                "ADD" or "APPEND" => new(VoidType, element),
                "INSERT" => new(VoidType, IntegerType, element),
                "REMOVEAT" => new(VoidType, IntegerType),
                "REMOVE" or "CONTAINS" => new(BooleanType, element),
                "INDEXOF" => new(IntegerType, element),
                "CLEAR" => new(VoidType),
                "TOARRAY" => new(element + "[]"),
                _ => null
            };
        }

        var key = arguments[0];
        var value = arguments[1];
        return operation switch
        {
            "ADD" => new(VoidType, key, value),
            "CONTAINSKEY" or "REMOVE" => new(BooleanType, key),
            "CLEAR" => new(VoidType),
            "KEYS" => new(key + "[]"),
            "VALUES" => new(value + "[]"),
            _ => null
        };
    }

    private static bool IsCollectionCount(string member) => NameIs(member, "Count") || NameIs(member, "Length");

    private sealed record Variable(string Type, bool IsMutable);

    private sealed class Scope(Scope? parent = null)
    {
        private readonly Dictionary<string, Variable> variables = new(Names);

        public void Declare(string name, string type, SourceSpan span, bool mutable = true)
        {
            if (NameIs(name, "Me") && mutable)
                throw new BasicException(span, "'Me' is reserved for the current object.");

            if (!variables.TryAdd(name, new Variable(type, mutable)))
                throw new BasicException(span, $"Variable '{name}' is already declared in this scope.");
        }

        public Variable? Find(string name) =>
            variables.TryGetValue(name, out var variable) ? variable : parent?.Find(name);

        public Variable Lookup(string name, SourceSpan span) =>
            Find(name) ?? throw new BasicException(span, $"Unknown variable '{name}'.");

        internal Dictionary<string, string> VisibleTypes()
        {
            var types = parent?.VisibleTypes() ?? new Dictionary<string, string>(Names);
            foreach (var (name, variable) in variables)
                types[name] = variable.Type;
            return types;
        }
    }

    private sealed class ClassInfo(ClassDecl declaration)
    {
        public ClassDecl Declaration { get; } = declaration;
        public Dictionary<string, MemberDecl> Members { get; } = new(Names);
        public ClassInfo? BaseClass { get; set; }
        public HashSet<string> Interfaces { get; } = new(Names);
    }

    private sealed class InterfaceInfo(InterfaceDecl declaration)
    {
        public InterfaceDecl Declaration { get; } = declaration;
        public Dictionary<string, MemberDecl> Members { get; } = new(Names);
        public HashSet<string> Ancestors { get; } = new(Names);
    }

    private sealed record ResolvedMember(ClassInfo Owner, MemberDecl Declaration);

    private sealed class RecordInfo(RecordDecl declaration)
    {
        public RecordDecl Declaration { get; } = declaration;
        public Dictionary<string, FieldDecl> Fields { get; } = new(Names);
    }

    private sealed class EnumInfo(EnumDecl declaration)
    {
        public EnumDecl Declaration { get; } = declaration;
        public Dictionary<string, EnumMemberDecl> Members { get; } = new(Names);
    }

    // Whether an Exit or Continue can reach an enclosing loop. Finally must complete, so it hides outer loops.
    private enum LoopReach { None, Open, Closed }

    private sealed record Context(Scope Scope, ClassInfo? Class, string? ReturnType, string ModulePrefix = "",
        bool InCatch = false, bool InFinally = false, LoopReach ForLoop = LoopReach.None, LoopReach WhileLoop = LoopReach.None)
    {
        public Context Child() => this with { Scope = new Scope(Scope) };

        public Context FinallyChild() => Child() with { InFinally = true, ForLoop = Close(ForLoop), WhileLoop = Close(WhileLoop) };

        private static LoopReach Close(LoopReach loop) => loop == LoopReach.None ? LoopReach.None : LoopReach.Closed;
    }

    private sealed class Checker(ProgramSyntax program, GenericSpecializer? specializer = null)
    {
        private readonly Dictionary<string, ClassInfo> classes = new(Names);
        private readonly Dictionary<string, InterfaceInfo> interfaces = new(Names);
        private readonly Dictionary<string, RecordInfo> records = new(Names);
        private readonly Dictionary<string, EnumInfo> enums = new(Names);
        private readonly Dictionary<string, RoutineDecl> routines = new(Names);
        private readonly HashSet<string> declaredTypes = new(Names);

        public HashSet<string> UsedBuiltins { get; } = new(Names);

        public void Check()
        {
            CollectDeclarations();

            foreach (var routine in program.Routines)
                CheckRoutine(routine, null);

            foreach (var info in classes.Values)
            {
                if (info.Declaration.IsNativeApi)
                    continue;
                foreach (var member in info.Members.Values)
                {
                    if (member.VirtualKind == VirtualKind.Abstract)
                        continue;
                    switch (member)
                    {
                        case RoutineDecl routine:
                            CheckRoutine(routine, info);
                            break;
                        case PropertyDecl property:
                            CheckProperty(property, info);
                            break;
                    }
                }
            }

            CheckStatements(program.Statements, new Context(new Scope(), null, null));
        }

        private void CollectDeclarations()
        {
            foreach (var declaration in program.Classes)
            {
                DeclareType(declaration.Name, declaration.Span, "Class");
                classes.Add(declaration.Name, new ClassInfo(declaration));
            }

            foreach (var declaration in program.Records)
            {
                DeclareType(declaration.Name, declaration.Span, "Value type");
                records.Add(declaration.Name, new RecordInfo(declaration));
            }

            foreach (var declaration in program.Enums)
            {
                DeclareType(declaration.Name, declaration.Span, "Enumeration");
                enums.Add(declaration.Name, new EnumInfo(declaration));
            }

            foreach (var declaration in program.Interfaces)
            {
                DeclareType(declaration.Name, declaration.Span, "Interface");
                interfaces.Add(declaration.Name, new InterfaceInfo(declaration));
            }

            LinkInheritance();

            foreach (var contract in interfaces.Values)
            {
                foreach (var member in contract.Declaration.Members)
                {
                    if (!contract.Members.TryAdd(member.Name, member))
                        throw new BasicException(member.Span, $"Member '{member.Name}' is already declared in interface '{contract.Declaration.Name}'.");
                    if (member.Access != Access.Public || member.VirtualKind != VirtualKind.None ||
                        NameIs(member.Name, "New"))
                        throw new BasicException(member.Span, "An interface member must be a public method or property signature.");

                    switch (member)
                    {
                        case RoutineDecl routine when routine.Body.Count == 0:
                            ValidateSignature(routine);
                            break;
                        case PropertyDecl property when property.Getter is null && property.Setter is null:
                            ResolveType(property.TypeName, property.Span);
                            break;
                        default:
                            throw new BasicException(member.Span, "An interface member must be a method or property signature without a body.");
                    }
                }
            }

            LinkInterfaceInheritance();

            foreach (var record in records.Values)
            {
                foreach (var field in record.Declaration.Fields)
                {
                    if (!record.Fields.TryAdd(field.Name, field))
                        throw new BasicException(field.Span, $"Field '{field.Name}' is already declared in value type '{record.Declaration.Name}'.");
                    ResolveType(field.TypeName, field.Span);
                }
            }

            foreach (var enumeration in enums.Values)
            {
                if (enumeration.Declaration.Members.Count == 0)
                    throw new BasicException(enumeration.Declaration.Span, $"Enumeration '{enumeration.Declaration.Name}' requires at least one member.");

                var values = new HashSet<long>();
                foreach (var member in enumeration.Declaration.Members)
                {
                    if (!enumeration.Members.TryAdd(member.Name, member))
                        throw new BasicException(member.Span, $"Member '{member.Name}' is already declared in enumeration '{enumeration.Declaration.Name}'.");
                    if (!values.Add(member.Value))
                        throw new BasicException(member.Span, $"Value {member.Value} is already used in enumeration '{enumeration.Declaration.Name}'.");
                }
            }

            ValidateRecordLayouts();

            foreach (var routine in program.Routines)
            {
                if (NameIs(routine.Name, "New"))
                    throw new BasicException(routine.Span, "A constructor must belong to a class.");
                if (!routines.TryAdd(routine.Name, routine))
                    throw new BasicException(routine.Span, $"Routine '{routine.Name}' is already declared.");
                ValidateSignature(routine);
            }

            foreach (var info in classes.Values)
            {
                foreach (var member in info.Declaration.Members)
                {
                    if (!info.Members.TryAdd(member.Name, member))
                        throw new BasicException(member.Span, $"Member '{member.Name}' is already declared in class '{info.Declaration.Name}'.");

                    if (NameIs(member.Name, "New") &&
                        (member is not RoutineDecl constructor || constructor.ReturnType is not null))
                    {
                        throw new BasicException(member.Span, "A constructor must be declared as Sub New.");
                    }

                    switch (member)
                    {
                        case FieldDecl field:
                            ResolveType(field.TypeName, field.Span);
                            break;
                        case PropertyDecl property:
                            ResolveType(property.TypeName, property.Span);
                            break;
                        case RoutineDecl routine:
                            ValidateSignature(routine);
                            break;
                    }
                }
            }
            foreach (var info in classes.Values)
                ValidateClassContracts(info);
        }

        private void LinkInheritance()
        {
            foreach (var info in classes.Values)
            {
                if (info.Declaration.BaseTypeName is { } baseName)
                {
                    if (!classes.TryGetValue(baseName, out var baseClass))
                        throw new BasicException(info.Declaration.Span, $"Unknown base class '{baseName}'.");
                    info.BaseClass = baseClass;
                }

                foreach (var interfaceName in info.Declaration.Interfaces)
                {
                    if (!interfaces.TryGetValue(interfaceName, out var contract))
                        throw new BasicException(info.Declaration.Span, $"Unknown interface '{interfaceName}'.");
                    if (!info.Interfaces.Add(contract.Declaration.Name))
                        throw new BasicException(info.Declaration.Span, $"Interface '{interfaceName}' is listed more than once.");
                }
            }

            var complete = new HashSet<ClassInfo>();
            foreach (var info in classes.Values)
            {
                var active = new HashSet<ClassInfo>();
                for (ClassInfo? current = info; current is not null && !complete.Contains(current); current = current.BaseClass)
                {
                    if (!active.Add(current))
                        throw new BasicException(info.Declaration.Span, $"Inheritance cycle involving class '{current.Declaration.Name}'.");
                }
                complete.UnionWith(active);
            }
        }

        private void LinkInterfaceInheritance()
        {
            var dependents = interfaces.Values.ToDictionary(info => info, _ => new List<InterfaceInfo>());
            var remainingParents = new Dictionary<InterfaceInfo, int>();
            var ready = new Queue<InterfaceInfo>();

            foreach (var info in interfaces.Values)
            {
                var parents = new HashSet<InterfaceInfo>();
                foreach (var parentName in info.Declaration.BaseInterfaces)
                {
                    if (!interfaces.TryGetValue(parentName, out var parent))
                        throw new BasicException(info.Declaration.Span, $"Unknown base interface '{parentName}'.");
                    if (!parents.Add(parent))
                        throw new BasicException(info.Declaration.Span, $"Base interface '{parentName}' is listed more than once.");
                    dependents[parent].Add(info);
                }

                remainingParents.Add(info, parents.Count);
                if (parents.Count == 0)
                    ready.Enqueue(info);
            }

            var completed = 0;
            while (ready.TryDequeue(out var info))
            {
                completed++;
                foreach (var child in dependents[info])
                {
                    child.Ancestors.Add(info.Declaration.Name);
                    child.Ancestors.UnionWith(info.Ancestors);
                    foreach (var inheritedMember in info.Members.Values)
                    {
                        if (child.Members.TryGetValue(inheritedMember.Name, out var existing))
                        {
                            if (!SignaturesMatch(existing, inheritedMember))
                                throw new BasicException(child.Declaration.Span,
                                    $"Conflicting signatures for member '{inheritedMember.Name}' in interface '{child.Declaration.Name}'.");
                        }
                        else
                        {
                            child.Members.Add(inheritedMember.Name, inheritedMember);
                        }
                    }

                    remainingParents[child]--;
                    if (remainingParents[child] == 0)
                        ready.Enqueue(child);
                }
            }

            if (completed != interfaces.Count)
            {
                var unresolved = remainingParents.First(pair => pair.Value != 0).Key;
                throw new BasicException(unresolved.Declaration.Span,
                    $"Interface inheritance cycle prevents resolving '{unresolved.Declaration.Name}'.");
            }
        }

        private static ResolvedMember? FindClassMember(ClassInfo? info, string name)
        {
            for (var current = info; current is not null; current = current.BaseClass)
            {
                if (current.Members.TryGetValue(name, out var member))
                    return new ResolvedMember(current, member);
            }
            return null;
        }

        private static bool IsSameOrDerived(ClassInfo? info, ClassInfo expected)
        {
            for (var current = info; current is not null; current = current.BaseClass)
            {
                if (current == expected)
                    return true;
            }
            return false;
        }

        private bool Implements(ClassInfo info, string interfaceName)
        {
            for (ClassInfo? current = info; current is not null; current = current.BaseClass)
            {
                foreach (var implemented in current.Interfaces)
                {
                    if (NameIs(implemented, interfaceName) || interfaces[implemented].Ancestors.Contains(interfaceName))
                        return true;
                }
            }
            return false;
        }

        private void ValidateClassContracts(ClassInfo info)
        {
            foreach (var member in info.Members.Values)
            {
                var isConstructor = NameIs(member.Name, "New");

                if (member.VirtualKind != VirtualKind.None &&
                    (member.Access == Access.Private || isConstructor || member is FieldDecl))
                    throw new BasicException(member.Span, $"Member '{member.Name}' cannot be abstract, overridable or override an inherited member.");

                if (member.VirtualKind == VirtualKind.Abstract)
                {
                    if (!info.Declaration.IsAbstract)
                        throw new BasicException(member.Span, $"Abstract member '{member.Name}' requires an abstract class.");
                    if (member is not RoutineDecl { Body.Count: 0 } &&
                        member is not PropertyDecl { Getter: null, Setter: null })
                        throw new BasicException(member.Span, $"Abstract member '{member.Name}' must be a method or property signature without a body.");
                }

                var inherited = isConstructor ? null : FindClassMember(info.BaseClass, member.Name);
                if (member.VirtualKind == VirtualKind.Overrides)
                {
                    if (inherited is null || inherited.Declaration.VirtualKind == VirtualKind.None)
                        throw new BasicException(member.Span, $"Cannot override '{member.Name}': no overridable base member exists.");
                    if (member.Access != inherited.Declaration.Access || !SignaturesMatch(inherited.Declaration, member))
                        throw new BasicException(member.Span, $"Override of '{member.Name}' must match the base member signature and access.");
                }
                else if (inherited is not null)
                {
                    throw new BasicException(member.Span,
                        $"Member '{member.Name}' would hide an inherited member; only an explicit override of an overridable member is permitted.");
                }
            }

            if (info.BaseClass is not null && !info.Members.ContainsKey("New"))
                CheckBaseConstructor(info, [], info.Declaration.Span, new Context(new Scope(), null, VoidType));

            if (!info.Declaration.IsAbstract)
            {
                var effectiveMemberNames = new HashSet<string>(Names);
                for (ClassInfo? current = info; current is not null; current = current.BaseClass)
                {
                    foreach (var member in current.Members.Values)
                    {
                        if (effectiveMemberNames.Add(member.Name) && member.VirtualKind == VirtualKind.Abstract)
                            throw new BasicException(info.Declaration.Span,
                                $"Class '{info.Declaration.Name}' must implement abstract member '{member.Name}'.");
                    }
                }
            }

            var implementedInterfaces = new HashSet<string>(Names);
            for (ClassInfo? current = info; current is not null; current = current.BaseClass)
                implementedInterfaces.UnionWith(current.Interfaces);

            var requirements = new Dictionary<string, (string InterfaceName, MemberDecl Member)>(Names);
            foreach (var interfaceName in implementedInterfaces)
            {
                var contract = interfaces[interfaceName];
                foreach (var required in contract.Members.Values)
                {
                    if (!requirements.TryGetValue(required.Name, out var existing) ||
                        SignaturesMatch(existing.Member, required, interfaceContract: true))
                    {
                        // Keep the stronger requirement when read-only and writable property contracts coincide.
                        requirements[required.Name] = (interfaceName, required);
                    }
                    else if (!SignaturesMatch(required, existing.Member, interfaceContract: true))
                    {
                        throw new BasicException(info.Declaration.Span,
                            $"Conflicting interface contracts for member '{required.Name}' in class '{info.Declaration.Name}' from '{existing.InterfaceName}' and '{interfaceName}'.");
                    }
                }
            }

            foreach (var (interfaceName, required) in requirements.Values)
            {
                var implementation = FindClassMember(info, required.Name);
                if (implementation is null && info.Declaration.IsAbstract)
                    continue;
                if (implementation is null || implementation.Declaration.Access != Access.Public ||
                    implementation.Owner.Declaration.IsNativeApi && NameIs(implementation.Declaration.Name, "AuthToken") ||
                    !SignaturesMatch(required, implementation.Declaration, interfaceContract: true))
                {
                    throw new BasicException(info.Declaration.Span,
                        $"Class '{info.Declaration.Name}' does not implement member '{required.Name}' of interface '{interfaceName}' with a matching public signature.");
                }
            }
        }

        private bool SignaturesMatch(MemberDecl required, MemberDecl actual, bool interfaceContract = false)
        {
            if (required is RoutineDecl expectedRoutine && actual is RoutineDecl actualRoutine)
            {
                return ReturnType(expectedRoutine) == ReturnType(actualRoutine) &&
                    expectedRoutine.Parameters.Count == actualRoutine.Parameters.Count &&
                    expectedRoutine.Parameters.Zip(actualRoutine.Parameters).All(pair =>
                        ResolveType(pair.First.TypeName, pair.First.Span) == ResolveType(pair.Second.TypeName, pair.Second.Span));
            }

            if (required is PropertyDecl expectedProperty && actual is PropertyDecl actualProperty)
            {
                return ResolveType(expectedProperty.TypeName, expectedProperty.Span) ==
                    ResolveType(actualProperty.TypeName, actualProperty.Span) &&
                    (expectedProperty.IsReadOnly == actualProperty.IsReadOnly ||
                     interfaceContract && expectedProperty.IsReadOnly);
            }

            return false;
        }

        private void DeclareType(string name, SourceSpan span, string kind)
        {
            if (BuiltinTypes.Any(type => NameIs(type, name)) ||
                NameIs(name, NothingType) || NameIs(name, VoidType) || IsCollectionDefinition(name) || NameIs(name, "KeyValuePair") ||
                TryCollectionType(name, out _, out _) || TryPairType(name, out _))
            {
                throw new BasicException(span, $"{kind} name '{name}' conflicts with a built-in type.");
            }

            if (!declaredTypes.Add(name))
                throw new BasicException(span, $"{kind} '{name}' is already declared as a type.");
        }

        private void ValidateRecordLayouts()
        {
            var complete = new HashSet<string>(Names);
            var active = new HashSet<string>(Names);

            foreach (var record in records.Values)
                Visit(record);

            void Visit(RecordInfo record)
            {
                var name = record.Declaration.Name;
                if (complete.Contains(name))
                    return;

                active.Add(name);
                foreach (var field in record.Fields.Values)
                {
                    // Arrays and class references do not contribute to the inline value layout.
                    if (!records.TryGetValue(field.TypeName, out var nested))
                        continue;
                    if (active.Contains(nested.Declaration.Name))
                    {
                        throw new BasicException(field.Span,
                            $"Field '{field.Name}' creates a by-value type cycle involving '{nested.Declaration.Name}'.");
                    }
                    Visit(nested);
                }
                active.Remove(name);
                complete.Add(name);
            }
        }

        private string ResolveType(string typeName, SourceSpan span)
        {
            if (IsArray(typeName))
            {
                var elementType = typeName[..^2];
                if (IsArray(elementType))
                    throw new BasicException(span, "Only one-dimensional arrays are supported.");
                return ResolveType(elementType, span) + "[]";
            }

            var primitive = BuiltinTypes.FirstOrDefault(type => NameIs(typeName, type));
            if (primitive is not null)
                return primitive;
            if (classes.TryGetValue(typeName, out var classInfo))
                return classInfo.Declaration.Name;
            if (interfaces.TryGetValue(typeName, out var interfaceInfo))
                return interfaceInfo.Declaration.Name;
            if (records.TryGetValue(typeName, out var recordInfo))
                return recordInfo.Declaration.Name;
            if (enums.TryGetValue(typeName, out var enumInfo))
                return enumInfo.Declaration.Name;
            if (IsCollectionDefinition(typeName))
                throw new BasicException(span, $"Collection '{typeName}' requires type arguments.");
            if (NameIs(typeName, "KeyValuePair"))
                throw new BasicException(span, "KeyValuePair requires two type arguments.");
            if (TryPairType(typeName, out var pairArguments))
            {
                if (pairArguments.Count != 2)
                    throw new BasicException(span, "KeyValuePair requires two type arguments.");
                return GenericTypeNames.Format("KeyValuePair", pairArguments.Select(type => ResolveType(type, span)));
            }
            if (TryCollectionType(typeName, out var collection, out var arguments))
            {
                bool isList = NameIs(collection, "List");
                int expected = isList ? 1 : 2;
                if (arguments.Count != expected)
                    throw new BasicException(span, $"'{collection}' requires {expected} type argument(s).");
                var types = arguments.Select(argument => ResolveType(argument, span)).ToArray();
                if (!isList && !IsDictionaryKeyType(types[0]))
                    throw new BasicException(span, $"Dictionary key type '{types[0]}' must be Integer, Double, Boolean, String, DateTime, Duration or an enumeration.");
                return GenericTypeNames.Format(isList ? "List" : "Dictionary", types);
            }

            throw new BasicException(span, $"Unknown type '{typeName}'.");
        }

        private bool IsDictionaryKeyType(string type) =>
            type is IntegerType or DoubleType or BooleanType or StringType or DateTimeType or DurationType ||
            enums.ContainsKey(type);

        private bool IsAssignable(string expected, string actual)
        {
            if (expected == actual ||
                actual == IntegerType && expected is DoubleType or DecimalType or NullableIntegerType or NullableDecimalType ||
                actual == DecimalType && expected == NullableDecimalType ||
                actual == StringType && expected == NullableStringType)
                return true;

            if (actual == NothingType)
                return classes.ContainsKey(expected) || interfaces.ContainsKey(expected) || IsArray(expected) ||
                    expected is CsvTableType or DataSnapshotType or DataCursorType or JsonValueType or ExceptionType or HttpResponseType or PatternLibrary.MatchResultType or NullableIntegerType or NullableDecimalType or NullableStringType ||
                    McpBindings.IsType(expected) || InferenceBindings.IsType(expected) || MapBindings.IsType(expected) || UiBindings.IsType(expected) || DatabaseBindings.IsType(expected) || TryCollectionType(expected, out _, out _) || TryPairType(expected, out _);

            if (interfaces.TryGetValue(actual, out var actualInterface))
                return actualInterface.Ancestors.Contains(expected);

            if (!classes.TryGetValue(actual, out var actualClass))
                return false;

            return (classes.TryGetValue(expected, out var expectedClass) && IsSameOrDerived(actualClass, expectedClass)) ||
                (interfaces.ContainsKey(expected) && Implements(actualClass, expected));
        }

        private void RequireAssignable(string expected, string actual, SourceSpan span, string subject)
        {
            if (!IsAssignable(expected, actual))
                throw new BasicException(span, $"{subject} expects {expected}, but received {actual}." + OptionalValues.Advice(expected, actual));
        }

        private string ReturnType(RoutineDecl routine) =>
            routine.ReturnType is null ? VoidType : ResolveType(routine.ReturnType, routine.Span);

        private void ValidateSignature(RoutineDecl routine)
        {
            ReturnType(routine);
            var parameters = new Scope();
            foreach (var parameter in routine.Parameters)
                parameters.Declare(parameter.Name, ResolveType(parameter.TypeName, parameter.Span), parameter.Span);
        }

        private Context MakeRoutineContext(ClassInfo? info, string returnType, SourceSpan span)
        {
            var scope = new Scope();
            if (info is not null)
                scope.Declare("Me", info.Declaration.Name, span, mutable: false);
            return new Context(scope, info, returnType, ModulePrefix(info?.Declaration.Name));
        }

        private static string ModulePrefix(string? qualifiedName)
        {
            if (qualifiedName is null)
                return "";
            if (GenericTypeNames.TryParse(qualifiedName, out var definition, out _))
                qualifiedName = definition;
            int separator = qualifiedName.LastIndexOf('.');
            return separator < 0 ? "" : qualifiedName[..(separator + 1)];
        }

        private void CheckRoutine(RoutineDecl routine, ClassInfo? info)
        {
            var returnType = ReturnType(routine);
            var context = MakeRoutineContext(info, returnType, routine.Span);
            if (info is null)
                context = context with { ModulePrefix = ModulePrefix(routine.Name) };

            foreach (var parameter in routine.Parameters)
                context.Scope.Declare(parameter.Name, ResolveType(parameter.TypeName, parameter.Span), parameter.Span);

            var statements = routine.Body;
            if (NameIs(routine.Name, "New") && info?.BaseClass is not null)
            {
                var argumentScope = new Scope();
                foreach (var parameter in routine.Parameters)
                    argumentScope.Declare(parameter.Name, ResolveType(parameter.TypeName, parameter.Span), parameter.Span);

                var explicitCall = statements.Count > 0 ? AsBaseConstructorCall(statements[0]) : null;
                CheckBaseConstructor(info, explicitCall?.Arguments ?? [], explicitCall?.Span ?? routine.Span,
                    new Context(argumentScope, null, VoidType, context.ModulePrefix));
                if (explicitCall is not null)
                    statements = statements.Skip(1).ToArray();
            }

            if (!CheckStatements(statements, context) && returnType != VoidType)
                throw new BasicException(routine.Span, $"Function '{routine.Name}' must return a value on every path.");
        }

        private static CallExpr? AsBaseConstructorCall(Stmt statement) =>
            statement is ExprStmt { Expression: CallExpr { Callee: MemberExpr
                { Receiver: BaseExpr, Name: var name } } call } && NameIs(name, "New")
                ? call : null;

        private void CheckBaseConstructor(ClassInfo info, IReadOnlyList<Expr> arguments, SourceSpan span, Context argumentContext)
        {
            var baseClass = info.BaseClass!;
            if (baseClass.Declaration.IsNativeApi)
            {
                CheckApiConstructor(arguments, span, argumentContext);
                return;
            }
            if (baseClass.Members.TryGetValue("New", out var member) && member is RoutineDecl constructor)
            {
                if (constructor.Access == Access.Private)
                    throw new BasicException(span, $"Base constructor of '{baseClass.Declaration.Name}' is private.");
                CheckArguments($"Base constructor of {baseClass.Declaration.Name}", constructor.Parameters, arguments, span, argumentContext);
            }
            else if (arguments.Count != 0)
            {
                throw new BasicException(span, $"Base class '{baseClass.Declaration.Name}' has a zero-argument default constructor.");
            }
        }

        private void CheckProperty(PropertyDecl property, ClassInfo info)
        {
            var type = ResolveType(property.TypeName, property.Span);
            if (property.Getter is null)
            {
                if (property.IsReadOnly || property.Setter is not null)
                    throw new BasicException(property.Span, $"Property '{property.Name}' requires a Get block.");
                return;
            }

            if (property.IsReadOnly && property.Setter is not null)
                throw new BasicException(property.Span, $"Read-only property '{property.Name}' cannot have a Set block.");

            if (!property.IsReadOnly && property.Setter is null)
                throw new BasicException(property.Span, $"Writable property '{property.Name}' requires a Set block.");

            var getterContext = MakeRoutineContext(info, type, property.Span);
            if (!CheckStatements(property.Getter, getterContext))
                throw new BasicException(property.Span, $"Getter for '{property.Name}' must return a value on every path.");

            if (property.Setter is not null)
            {
                var setterContext = MakeRoutineContext(info, VoidType, property.Span);
                setterContext.Scope.Declare("Value", type, property.Span);
                CheckStatements(property.Setter, setterContext);
            }
        }

        private bool CheckStatements(IReadOnlyList<Stmt> statements, Context context)
        {
            var alwaysReturns = false;
            foreach (var statement in statements)
            {
                // Even unreachable statements must have valid types.
                alwaysReturns = CheckStatement(statement, context) || alwaysReturns;
            }

            return alwaysReturns;
        }

        private bool CheckStatement(Stmt statement, Context context)
        {
            switch (statement)
            {
                case DimStmt dim:
                    CheckDeclaration(dim, context);
                    return false;
                case AssignStmt assignment:
                    var targetType = CheckAssignmentTarget(assignment.Target, context);
                    var valueType = CheckValue(assignment.Value, context);
                    RequireAssignable(targetType, valueType, assignment.Value.Span, "Assignment");
                    return false;
                case PrintStmt print:
                    CheckValue(print.Value, context);
                    return false;
                case ExprStmt { Expression: CallExpr call } expression:
                    expression.BoundWatch = BindWatch(call, context);
                    if (expression.BoundWatch is null)
                        CheckCall(call, context);
                    return false;
                case ExprStmt expression:
                    throw new BasicException(expression.Span, "Only a routine or method call can be used as a statement.");
                case ReturnStmt returned:
                    CheckReturn(returned, context);
                    return true;
                case IfStmt conditional:
                    CheckCondition(conditional.Condition, context);
                    var thenReturns = CheckStatements(conditional.Then, context.Child());
                    var elseReturns = CheckStatements(conditional.Else, context.Child());
                    return thenReturns && elseReturns;
                case WhileStmt loop:
                    CheckCondition(loop.Condition, context);
                    // Keep transient lexical type information for preparing verified
                    // native regions without executing their enclosing declarations.
                    NativeLoopCatalog.RememberTypes(loop, context.Scope.VisibleTypes());
                    CheckStatements(loop.Body, context.Child() with { WhileLoop = LoopReach.Open });
                    return false;
                case ForStmt loop:
                    CheckFor(loop, context);
                    return false;
                case ForEachStmt loop:
                    CheckForEach(loop, context);
                    return false;
                case AsyncStmt async:
                    CheckAsync(async, context);
                    return false;
                case ThrowStmt thrown:
                    CheckThrow(thrown, context);
                    return true;
                case TryStmt attempt:
                    return CheckTry(attempt, context);
                case TransactionStmt transaction:
                    return CheckStatements(transaction.Body, context.Child());
                // Neither can complete normally, and both occur only within a loop, whose own result is unaffected.
                case ExitStmt exit:
                    CheckLoopControl("Exit", exit.Loop, exit.Span, context);
                    return true;
                case ContinueStmt next:
                    CheckLoopControl("Continue", next.Loop, next.Span, context);
                    return true;
                case ConstStmt constant:
                    throw new BasicException(constant.Span, "Compiled program metadata contains an unresolved constant.");
                default:
                    throw new InvalidOperationException($"Unhandled statement {statement.GetType().Name}.");
            }
        }

        private static void CheckLoopControl(string word, string loop, SourceSpan span, Context context)
        {
            var reach = loop switch
            {
                "For" => context.ForLoop,
                "While" => context.WhileLoop,
                _ => throw new BasicException(span, $"Unknown loop '{loop}'.")
            };
            if (reach == LoopReach.Closed)
                throw new BasicException(span, $"{word} {loop} is not permitted to leave a Finally block.");
            if (reach == LoopReach.None)
                throw new BasicException(span, $"{word} {loop} is only permitted inside a {loop} loop.");
        }

        private void CheckAsync(AsyncStmt async, Context context)
        {
            string operation = async.IsWait ? "Wait" : "Async";
            string resultType = ResolveType(async.ResultType, async.Span);
            var sender = async.Sender as CallExpr ?? new CallExpr(async.Sender, [], async.Sender.Span);
            string senderType = CheckCall(sender, context);
            async.BoundSender = sender;
            RequireAssignable(resultType, senderType == VoidType ? NothingType : senderType, async.Sender.Span,
                $"{operation} sender result");
            CheckAsyncHandler(async.Handler, resultType, operation, context);
            if (async.Timeout is not null)
            {
                if (!async.IsWait)
                    throw new BasicException(async.Timeout.Span, "Only Wait may have a timeout.");
                CheckTimeout(async.Timeout, operation, context);
            }
        }

        // Watch(path, handler[, timeout][, includeSubdirectories]) and the same from a path schedule their handler
        // as Async does, but deliver a path to it for every change. A user's own Watch takes precedence.
        private AsyncStmt? BindWatch(CallExpr call, Context context)
        {
            Expr path;
            Expr[] options;
            string? callee = (call.Callee as MemberExpr)?.Name ?? (call.Callee as NameExpr)?.Name ?? (call.Callee as BuiltinNameExpr)?.Name;
            if (callee is null || !FileSystemLibrary.IsWatch(callee))
                return null;
            if (call.Callee is MemberExpr member)
            {
                string localName = context.ModulePrefix + member.Name;
                if (member.Receiver is BaseExpr || routines.ContainsKey(localName) || specializer?.HasRoutine(localName) == true ||
                    CheckReceiverType(member.Receiver, context) != StringType)
                    return null;
                call.ReceiverRoutine = new ReceiverRoutineBinding(member.Name, true);
                (path, options) = (member.Receiver, call.Arguments.ToArray());
            }
            else
            {
                if (call.Callee is NameExpr && (routines.ContainsKey(callee) || specializer?.HasRoutine(callee) == true) ||
                    call.Arguments.Count == 0)
                    return null;
                (path, options) = (call.Arguments[0], call.Arguments.Skip(1).ToArray());
            }
            RejectGenericArguments(call);
            if (context.ModulePrefix.Length == 0)
                UsedBuiltins.Add(callee);
            if (options.Length is < 1 or > 3)
                throw new BasicException(call.Span, "Watch expects a path and a handler, then optionally a timeout and True to include subdirectories.");

            RequireAssignable(StringType, CheckValue(path, context), path.Span, "Watch path");
            CheckAsyncHandler(options[0], StringType, "Watch", context);
            if (options.Length > 1 && (options.Length == 3 || CheckValue(options[1], context) != BooleanType))
                CheckTimeout(options[1], "Watch", context);
            if (options.Length == 3)
                RequireAssignable(BooleanType, CheckValue(options[2], context), options[2].Span, "Watch includeSubdirectories");
            var sender = new CallExpr(new BuiltinNameExpr("Watch", call.Callee.Span), [path, .. options.Skip(1)], call.Span);
            return new AsyncStmt(sender, StringType, options[0], call.Span) { BoundSender = sender };
        }

        private void CheckTimeout(Expr timeout, string operation, Context context)
        {
            string type = CheckValue(timeout, context);
            if (type is not (IntegerType or DoubleType or DurationType))
                throw new BasicException(timeout.Span, $"{operation} timeout must be a Duration or number of seconds.");
        }

        private void CheckAsyncHandler(Expr reference, string resultType, string operation, Context context)
        {
            RoutineDecl handlerRoutine;
            if (reference is NameExpr handler)
                handlerRoutine = ResolveAsyncRoutine(handler, operation, "handler");
            else if (reference is MemberExpr member)
            {
                if (NameIs(member.Name, "New"))
                    throw new BasicException(member.Span, $"The {operation} handler cannot be a constructor.");
                string receiverType = CheckReceiverType(member.Receiver, context);
                if (specializer is not null)
                {
                    // A generic routine reference needs its own binding mechanism. Do not
                    // confuse an open generic method with a missing ordinary method.
                    if (classes.TryGetValue(receiverType, out var receiverClass))
                    {
                        for (ClassInfo? owner = receiverClass; owner is not null; owner = owner.BaseClass)
                            if (specializer.HasMethod(owner.Declaration.Name, member.Name))
                                throw new BasicException(member.Span, $"The {operation} handler must be a non-generic routine or method.");
                    }
                    if (interfaces.TryGetValue(receiverType, out var receiverInterface) &&
                        new[] { receiverInterface.Declaration.Name }.Concat(receiverInterface.Ancestors)
                            .Any(owner => specializer.HasMethod(owner, member.Name)))
                        throw new BasicException(member.Span, $"The {operation} handler must be a non-generic routine or method.");
                }
                if (ResolveReferenceMember(member, context, receiverType) is not RoutineDecl method)
                    throw new BasicException(member.Span, $"{operation} handler '{member.Name}' is not a method.");
                handlerRoutine = method;
            }
            else
                throw new BasicException(reference.Span, $"{operation} handler must name a user routine or method.");

            if (handlerRoutine.Parameters.Count != 1)
                throw new BasicException(reference.Span, $"{operation} handler must have exactly one parameter.");
            var parameter = handlerRoutine.Parameters[0];
            RequireAssignable(ResolveType(parameter.TypeName, parameter.Span), resultType, reference.Span,
                $"{operation} handler parameter");
        }

        private RoutineDecl ResolveAsyncRoutine(NameExpr reference, string operation, string role)
        {
            if (specializer is not null && specializer.HasRoutine(reference.Name))
                throw new BasicException(reference.Span, $"The {operation} {role} must be a non-generic routine.");
            return routines.TryGetValue(reference.Name, out var routine)
                ? routine
                : throw new BasicException(reference.Span, $"{operation} {role} '{reference.Name}' must name a user routine.");
        }

        private void CheckThrow(ThrowStmt thrown, Context context)
        {
            if (thrown.Value is null)
            {
                if (!context.InCatch)
                    throw new BasicException(thrown.Span, "Throw without a value is only permitted inside Catch.");
                return;
            }
            string type = CheckValue(thrown.Value, context);
            if (type is not (StringType or ExceptionType))
                throw new BasicException(thrown.Value.Span, $"Throw expects String or Exception, but received {type}.");
        }

        private bool CheckTry(TryStmt attempt, Context context)
        {
            if (attempt.Catch is null && attempt.Finally is null)
                throw new BasicException(attempt.Span, "Try requires Catch or Finally.");
            bool bodyExits = CheckStatements(attempt.Body, context.Child());
            bool handlerExits = true;
            if (attempt.Catch is { } handler)
            {
                var catchContext = context.Child() with { InCatch = true };
                if (handler.Variable is not null)
                    catchContext.Scope.Declare(handler.Variable, ExceptionType, handler.Span, mutable: false);
                handlerExits = CheckStatements(handler.Body, catchContext);
            }
            bool cleanupExits = attempt.Finally is { } cleanup &&
                CheckStatements(cleanup.Body, context.FinallyChild());
            return cleanupExits || bodyExits && handlerExits;
        }

        private void CheckDeclaration(DimStmt declaration, Context context)
        {
            var initializerType = declaration.Initializer is null
                ? null
                : CheckValue(declaration.Initializer, context);

            string declaredType;
            if (declaration.TypeName is null)
            {
                if (initializerType is null || initializerType == NothingType)
                    throw new BasicException(declaration.Span, $"Specify a type for '{declaration.Name}'.");

                // Preserve old bytecode encoding for existing inferred types.
                // New closed generic and nullable types require their static identity.
                declaration.InferredType = initializerType is NullableIntegerType or NullableDecimalType or NullableStringType || initializerType.Contains("(Of ", StringComparison.OrdinalIgnoreCase)
                    ? initializerType : null;
                declaredType = initializerType;
            }
            else
            {
                declaredType = ResolveType(declaration.TypeName, declaration.Span);
                if (initializerType is not null)
                    RequireAssignable(declaredType, initializerType, declaration.Initializer!.Span, $"Variable '{declaration.Name}'");
            }

            // A closure reloads each snapshot into a local on entry to Invoke. Recognise the
            // compiler-only field name again when verifying a fully linked bytecode file.
            bool capture = declaration.Initializer is MemberExpr { Receiver: NameExpr { Name: "Me" } } field &&
                field.Name == ClosureExpr.CaptureField(declaration.Name);
            context.Scope.Declare(declaration.Name, declaredType, declaration.Span, mutable: !capture);
        }

        private void CheckReturn(ReturnStmt returned, Context context)
        {
            if (context.InFinally)
                throw new BasicException(returned.Span, "Return is not permitted inside Finally.");
            if (context.ReturnType is null)
                throw new BasicException(returned.Span, "Return is only permitted inside a routine or property accessor.");

            if (context.ReturnType == VoidType)
            {
                if (returned.Value is not null)
                    throw new BasicException(returned.Span, "This routine cannot return a value.");
                return;
            }

            if (returned.Value is null)
                throw new BasicException(returned.Span, $"Return requires a value of type {context.ReturnType}.");

            RequireAssignable(context.ReturnType, CheckValue(returned.Value, context), returned.Value.Span, "Return");
        }

        private void CheckCondition(Expr condition, Context context) =>
            RequireAssignable(BooleanType, CheckValue(condition, context), condition.Span, "Condition");

        private void CheckFor(ForStmt loop, Context context)
        {
            NativeLoopCatalog.RememberTypes(loop, context.Scope.VisibleTypes());
            RequireAssignable(IntegerType, CheckValue(loop.Start, context), loop.Start.Span, "For start");
            RequireAssignable(IntegerType, CheckValue(loop.End, context), loop.End.Span, "For end");
            if (loop.Step is not null)
                RequireAssignable(IntegerType, CheckValue(loop.Step, context), loop.Step.Span, "For step");

            var body = context.Child() with { ForLoop = LoopReach.Open };
            if (loop.TypeName is not null)
            {
                RequireAssignable(IntegerType, ResolveType(loop.TypeName, loop.Span), loop.Span, "For variable");
                body.Scope.Declare(loop.Variable, IntegerType, loop.Span);
            }
            else
            {
                var variable = context.Scope.Lookup(loop.Variable, loop.Span);
                RequireAssignable(IntegerType, variable.Type, loop.Span, "For variable");
                if (!variable.IsMutable)
                    throw new BasicException(loop.Span, $"For variable '{loop.Variable}' is read-only.");
            }

            CheckStatements(loop.Body, body);
        }

        private void CheckForEach(ForEachStmt loop, Context context)
        {
            NativeLoopCatalog.RememberTypes(loop, context.Scope.VisibleTypes());
            string collectionType = CheckValue(loop.Collection, context);
            string elementType;
            if (IsArray(collectionType))
                elementType = collectionType[..^2];
            else if (TryCollectionType(collectionType, out var definition, out var arguments))
                elementType = NameIs(definition, "List") ? arguments[0] : GenericTypeNames.Format("KeyValuePair", arguments);
            else
                throw new BasicException(loop.Collection.Span, $"For Each requires an array, List or Dictionary, but received {collectionType}.");

            string type = loop.TypeName is null ? elementType : ResolveType(loop.TypeName, loop.Span);
            RequireAssignable(type, elementType, loop.Span, "For Each variable");
            loop.InferredType = type;
            var body = context.Child() with { ForLoop = LoopReach.Open };
            body.Scope.Declare(loop.Variable, type, loop.Span);
            CheckStatements(loop.Body, body);
        }

        private string CheckAssignmentTarget(Expr target, Context context)
        {
            var type = CheckAssignmentTargetCore(target, context);
            target.CheckedType = type;
            return type;
        }

        private string CheckAssignmentTargetCore(Expr target, Context context)
        {
            switch (target)
            {
                case NameExpr name:
                    var variable = context.Scope.Lookup(name.Name, name.Span);
                    if (!variable.IsMutable)
                        throw new BasicException(name.Span, $"Variable '{name.Name}' is read-only.");
                    return variable.Type;
                case IndexExpr index:
                    return CheckIndex(index, context);
                case MemberExpr member:
                    return CheckMemberAssignment(member, context);
                default:
                    throw new BasicException(target.Span, "Assignment requires a variable, field, writable property or array element.");
            }
        }

        private string CheckMemberAssignment(MemberExpr member, Context context)
        {
            if (EnumMemberType(member, context) is not null)
                throw new BasicException(member.Span, $"Enumeration member '{member.Name}' is read-only.");

            var receiverType = CheckReceiverType(member.Receiver, context);
            if (receiverType == ExceptionType)
            {
                ExceptionMemberType(member);
                throw new BasicException(member.Span, $"Exception property '{member.Name}' is read-only.");
            }
            if (receiverType == HttpResponseType)
            {
                HttpResponseMemberType(member);
                throw new BasicException(member.Span, $"HttpResponse property '{member.Name}' is read-only.");
            }
            if (receiverType == PatternLibrary.MatchResultType)
            {
                PatternMemberType(member);
                throw new BasicException(member.Span, $"RegexMatchResult property '{member.Name}' is read-only.");
            }
            if (McpBindings.IsType(receiverType))
            {
                McpMemberType(member, receiverType);
                throw new BasicException(member.Span, $"{receiverType} property '{member.Name}' is read-only.");
            }
            if (InferenceBindings.IsType(receiverType))
            {
                InferenceMemberType(member, receiverType);
                throw new BasicException(member.Span, $"{receiverType} property '{member.Name}' is read-only.");
            }
            if (MapBindings.IsType(receiverType))
            {
                string propertyType = MapMemberType(member, receiverType);
                if (!MapBindings.IsWritable(receiverType, member.Name))
                    throw new BasicException(member.Span, $"{receiverType} property '{member.Name}' is read-only.");
                return propertyType;
            }
            if (DatabaseBindings.IsType(receiverType))
            {
                DatabaseMemberType(member, receiverType);
                throw new BasicException(member.Span, $"{receiverType} property '{member.Name}' is read-only.");
            }
            if (UiBindings.IsType(receiverType))
            {
                string propertyType = UiMemberType(member, receiverType);
                if (!UiBindings.IsWritable(receiverType, member.Name))
                    throw new BasicException(member.Span, $"{receiverType} property '{member.Name}' is read-only.");
                return propertyType;
            }
            if (TryPairType(receiverType, out var pairArguments))
            {
                PairPropertyType(member, pairArguments);
                throw new BasicException(member.Span, $"KeyValuePair property '{member.Name}' is read-only.");
            }
            if (IsArray(receiverType))
            {
                ArrayMemberType(member, receiverType);
                throw new BasicException(member.Span, $"Array {member.Name} is read-only.");
            }
            if (TryCollectionType(receiverType, out _, out _))
            {
                CollectionPropertyType(member, receiverType);
                throw new BasicException(member.Span, $"Collection property '{member.Name}' is read-only.");
            }

            if (records.TryGetValue(receiverType, out var record))
            {
                var field = ResolveRecordField(member, record);
                RequireWritableRecordStorage(member.Receiver, context);
                return ResolveType(field.TypeName, member.Span);
            }

            var declaration = ResolveReferenceMember(member, context, receiverType);
            if (declaration is PropertyDecl { IsReadOnly: true })
                throw new BasicException(member.Span, $"Property '{member.Name}' is read-only.");
            return MemberValueType(declaration, member.Span);
        }

        private void RequireWritableRecordStorage(Expr expression, Context context)
        {
            switch (expression)
            {
                case NameExpr name when context.Scope.Lookup(name.Name, name.Span).IsMutable:
                case IndexExpr:
                    return;
                case MemberExpr member:
                    var receiverType = CheckReceiverType(member.Receiver, context);
                    if (records.ContainsKey(receiverType))
                    {
                        RequireWritableRecordStorage(member.Receiver, context);
                        return;
                    }
                    if (classes.ContainsKey(receiverType) &&
                        ResolveReferenceMember(member, context, receiverType) is FieldDecl)
                        return;
                    break;
            }

            throw new BasicException(expression.Span, "Updating a value type field requires writable storage; assign the value to a variable before changing its fields.");
        }

        private string CheckValue(Expr expression, Context context)
        {
            var type = CheckExpression(expression, context);
            if (type == VoidType)
                throw new BasicException(expression.Span, "A Sub call does not produce a value.");
            return type;
        }

        private string CheckExpression(Expr expression, Context context)
        {
            var type = expression switch
            {
                LiteralExpr literal => LiteralType(literal),
                NameExpr name => context.Scope.Lookup(name.Name, name.Span).Type,
                BaseExpr baseExpression => throw new BasicException(baseExpression.Span, "MyBase can only be used as the receiver of a base member."),
                MemberExpr member => CheckMemberValue(member, context),
                IndexExpr index => CheckIndex(index, context),
                CallExpr call => CheckCall(call, context),
                NewExpr creation => CheckCreation(creation, context),
                NewArrayExpr creation => CheckArrayCreation(creation, context),
                CastExpr cast => CheckCast(cast, context),
                FunctionRefExpr => throw new BasicException(expression.Span, "Compiled program metadata contains an unresolved function reference."),
                ClosureExpr => throw new BasicException(expression.Span, "Compiled program metadata contains an unresolved closure."),
                UnaryExpr unary => CheckUnary(unary, context),
                BinaryExpr binary => CheckBinary(binary, context),
                _ => throw new InvalidOperationException($"Unhandled expression {expression.GetType().Name}.")
            };
            expression.CheckedType = type;
            return type;
        }

        private static string LiteralType(LiteralExpr literal) =>
            literal.Value switch
            {
                null => NothingType,
                long => IntegerType,
                double => DoubleType,
                decimal => DecimalType,
                bool => BooleanType,
                string => StringType,
                _ => throw new BasicException(literal.Span, "Invalid literal.")
            };

        private string CheckCast(CastExpr cast, Context context)
        {
            var target = ResolveType(cast.TypeName, cast.Span);
            var source = CheckValue(cast.Value, context);
            if (!classes.ContainsKey(target) && !interfaces.ContainsKey(target))
                throw new BasicException(cast.Span, $"Cannot cast to '{target}': a cast target must be a class or interface type.");
            if (source != NothingType && !classes.ContainsKey(source) && !interfaces.ContainsKey(source))
                throw new BasicException(cast.Span, $"Cannot cast from '{source}': casts require an object or Nothing.");
            if (classes.ContainsKey(source) && classes.ContainsKey(target) &&
                !IsAssignable(source, target) && !IsAssignable(target, source))
                throw new BasicException(cast.Span, $"Cannot cast unrelated classes '{source}' and '{target}'.");

            return target;
        }

        private string CheckArrayCreation(NewArrayExpr creation, Context context)
        {
            var elementType = ResolveType(creation.ElementType, creation.Span);
            if (IsArray(elementType))
                throw new BasicException(creation.Span, "Only one-dimensional arrays are supported.");
            RequireAssignable(IntegerType, CheckValue(creation.Length, context), creation.Length.Span, "Array length");
            return elementType + "[]";
        }

        private string CheckIndex(IndexExpr index, Context context)
        {
            var receiverType = CheckValue(index.Receiver, context);
            if (TryCollectionType(receiverType, out var name, out var arguments))
            {
                bool list = NameIs(name, "List");
                RequireAssignable(list ? IntegerType : arguments[0], CheckValue(index.Index, context), index.Index.Span,
                    list ? "List index" : "Dictionary key");
                return list ? arguments[0] : arguments[1];
            }
            if (!IsArray(receiverType))
                throw new BasicException(index.Span, $"Type {receiverType} cannot be indexed.");
            RequireAssignable(IntegerType, CheckValue(index.Index, context), index.Index.Span, "Array index");
            return receiverType[..^2];
        }

        private string CheckMemberValue(MemberExpr member, Context context)
        {
            var enumType = EnumMemberType(member, context);
            if (enumType is not null)
                return enumType;

            var receiverType = CheckReceiverType(member.Receiver, context);
            if (receiverType == ExceptionType)
                return ExceptionMemberType(member);
            if (receiverType == HttpResponseType)
                return HttpResponseMemberType(member);
            if (receiverType == PatternLibrary.MatchResultType)
                return PatternMemberType(member);
            if (McpBindings.IsType(receiverType))
                return McpMemberType(member, receiverType);
            if (InferenceBindings.IsType(receiverType))
                return InferenceMemberType(member, receiverType);
            if (MapBindings.IsType(receiverType))
                return MapMemberType(member, receiverType);
            if (DatabaseBindings.IsType(receiverType))
                return DatabaseMemberType(member, receiverType);
            if (UiBindings.IsType(receiverType))
                return UiMemberType(member, receiverType);
            if (TryPairType(receiverType, out var pairArguments))
                return PairPropertyType(member, pairArguments);
            member.IsNullableArrayLength = false;
            if (IsArray(receiverType))
                return ArrayMemberType(member, receiverType);
            if (TryCollectionType(receiverType, out _, out _))
                return CollectionPropertyType(member, receiverType);
            if (records.TryGetValue(receiverType, out var record))
                return ResolveType(ResolveRecordField(member, record).TypeName, member.Span);
            var declaration = ResolveReferenceMember(member, context, receiverType);
            if (IsApiMember(declaration) && NameIs(declaration.Name, "AuthToken"))
                throw new BasicException(member.Span, "API property 'AuthToken' is write-only.");
            return MemberValueType(declaration, member.Span);
        }

        private string? EnumMemberType(MemberExpr member, Context context)
        {
            if (member.Receiver is not NameExpr name ||
                context.Scope.Find(name.Name) is not null ||
                !enums.TryGetValue(name.Name, out var enumeration))
                return null;

            if (!enumeration.Members.ContainsKey(member.Name))
                throw new BasicException(member.Span, $"Enumeration '{enumeration.Declaration.Name}' has no member named '{member.Name}'.");
            return enumeration.Declaration.Name;
        }

        private static string PairPropertyType(MemberExpr member, IReadOnlyList<string> arguments) =>
            member.Name.ToUpperInvariant() switch
            {
                "KEY" => arguments[0],
                "VALUE" => arguments[1],
                _ => throw new BasicException(member.Span, $"KeyValuePair has no property named '{member.Name}'.")
            };

        private static string? ExceptionPropertyType(string name) => name.ToUpperInvariant() switch
        {
            "MESSAGE" or "SOURCE" => StringType,
            "LINE" or "COLUMN" => IntegerType,
            _ => null
        };

        private static string ExceptionMemberType(MemberExpr member) => ExceptionPropertyType(member.Name) ??
            throw new BasicException(member.Span, $"Exception has no property named '{member.Name}'.");

        private static string DatabaseMemberType(MemberExpr member, string receiverType) =>
            DatabaseBindings.PropertyType(receiverType, member.Name) ?? (DatabaseBindings.HasMethod(receiverType, member.Name)
                ? throw new BasicException(member.Span, $"Method '{member.Name}' must be called.")
                : throw new BasicException(member.Span, $"{receiverType} has no property named '{member.Name}'."));

        private static string? HttpResponsePropertyType(string name) => name.ToUpperInvariant() switch
        {
            "STATUSCODE" => IntegerType,
            "URL" or "REASONPHRASE" or "BODY" => StringType,
            "DATA" => McpBindings.BinaryType,
            "ISSUCCESS" => BooleanType,
            "HEADERS" => BasicHttpResponse.ValuesTypeName,
            _ => null
        };

        private static bool IsHttpResponseMethod(string name) => NameIs(name, "HeaderValues") || NameIs(name, "QueryValues");

        private static string HttpResponseMemberType(MemberExpr member) =>
            HttpResponsePropertyType(member.Name) ?? (IsHttpResponseMethod(member.Name)
                ? throw new BasicException(member.Span, $"Method '{member.Name}' must be called.")
                : throw new BasicException(member.Span, $"HttpResponse has no property named '{member.Name}'."));

        private static string ArrayMemberType(MemberExpr member, string receiverType)
        {
            if (NameIs(member.Name, "Len"))
            {
                member.IsNullableArrayLength = true;
                return NullableIntegerType;
            }
            if (!NameIs(member.Name, "Length"))
                throw new BasicException(member.Span, $"Array type {receiverType} has no member named '{member.Name}'.");
            return IntegerType;
        }

        private static string CollectionPropertyType(MemberExpr member, string receiverType)
        {
            if (IsCollectionCount(member.Name))
                return IntegerType;
            if (FindCollectionMethod(receiverType, member.Name) is not null)
                throw new BasicException(member.Span, $"Method '{member.Name}' must be called.");
            throw new BasicException(member.Span, $"Collection '{receiverType}' has no member named '{member.Name}'.");
        }

        private static FieldDecl ResolveRecordField(MemberExpr member, RecordInfo record)
        {
            if (!record.Fields.TryGetValue(member.Name, out var field))
                throw new BasicException(member.Span, $"Value type '{record.Declaration.Name}' has no field named '{member.Name}'.");
            return field;
        }

        private string CheckReceiverType(Expr receiver, Context context)
        {
            if (receiver is BaseExpr)
            {
                var type = context.Class?.BaseClass?.Declaration.Name ??
                    throw new BasicException(receiver.Span, "MyBase requires an instance member of a derived class.");
                receiver.CheckedType = type;
                return type;
            }

            return CheckValue(receiver, context);
        }

        private MemberDecl ResolveReferenceMember(MemberExpr member, Context context, string receiverType)
        {
            if (interfaces.TryGetValue(receiverType, out var contract))
            {
                if (!contract.Members.TryGetValue(member.Name, out var signature))
                    throw new BasicException(member.Span, $"Interface '{receiverType}' has no member named '{member.Name}'.");
                return signature;
            }

            if (!classes.TryGetValue(receiverType, out var info))
                throw new BasicException(member.Span, $"Type {receiverType} has no class members.");
            var resolved = FindClassMember(info, member.Name) ??
                throw new BasicException(member.Span, $"Class '{receiverType}' has no member named '{member.Name}'.");

            CheckAccess(resolved.Owner, resolved.Declaration, member.Span, context);
            if (member.Receiver is BaseExpr && resolved.Declaration.VirtualKind == VirtualKind.Abstract)
                throw new BasicException(member.Span, $"Cannot access abstract member '{member.Name}' through MyBase.");
            return resolved.Declaration;
        }

        private bool IsApiMember(MemberDecl member) =>
            classes.TryGetValue(ApiType.Name, out var api) && api.Declaration.IsNativeApi &&
            api.Members.TryGetValue(member.Name, out var native) && ReferenceEquals(native, member);

        private static void CheckAccess(ClassInfo info, MemberDecl declaration, SourceSpan span, Context context)
        {
            if (declaration.Access == Access.Private && context.Class != info)
                throw new BasicException(span, $"Member '{declaration.Name}' of class '{info.Declaration.Name}' is private.");
            if (declaration.Access == Access.Protected && !IsSameOrDerived(context.Class, info))
                throw new BasicException(span, $"Member '{declaration.Name}' of class '{info.Declaration.Name}' is protected.");
        }

        private string MemberValueType(MemberDecl declaration, SourceSpan span) =>
            declaration switch
            {
                FieldDecl field => ResolveType(field.TypeName, span),
                PropertyDecl property => ResolveType(property.TypeName, span),
                _ => throw new BasicException(span, $"Method '{declaration.Name}' must be called.")
            };

        private string CheckCall(CallExpr call, Context context)
        {
            var type = CheckCallCore(call, context);
            call.CheckedType = type;
            return type;
        }

        private string CheckBuiltin(string name, IReadOnlyList<string> types, SourceSpan span)
        {
            if (!CollectionLibrary.IsCallback(name))
                return StandardLibrary.CheckCall(name, types, span, enums.ContainsKey, IsAssignable);

            if (types.Count != 2 || !IsArray(types[0]))
                throw new BasicException(span, $"'{name}' expects an array and a delegate.");

            // Widening conversions allowed on routine calls do not apply to callback parameters.
            string element = types[0][..^2];
            if (!interfaces.TryGetValue(types[1], out var contract) ||
                contract.Declaration.DelegateSignature() is not { Parameters: [var parameter], ReturnType: { } result } ||
                ResolveType(parameter.TypeName, span) != element)
                throw new BasicException(span, $"'{name}' requires a delegate taking exactly one {element} argument.");

            string returnType = ResolveType(result, span);
            if (NameIs(name, "ArrayMap"))
            {
                if (IsArray(returnType))
                    throw new BasicException(span, $"'{name}' cannot map to an array element of type {returnType}.");
                return returnType + "[]";
            }
            if (returnType != BooleanType)
                throw new BasicException(span, $"'{name}' requires a Boolean predicate.");
            return NameIs(name, "ArrayFilter") ? types[0] : BooleanType;
        }

        private string CheckCallCore(CallExpr call, Context context)
        {
            call.ReceiverRoutine = null;
            call.BoundBuiltinName = null;
            call.BoundDatabaseMethodName = null;
            RoutineDecl routine;
            switch (call.Callee)
            {
                case BuiltinNameExpr builtin:
                    ProgramLibrary.RequireProgram(builtin.Name, context.ModulePrefix, call.Span);
                    var builtinArguments = call.Arguments.Select(argument => CheckValue(argument, context)).ToArray();
                    if (StandardLibrary.IsTypedJsonBuiltin(builtin.Name))
                        return CheckTypedJsonCall(call, builtin.Name, builtinArguments);
                    RejectGenericArguments(call);
                    return CheckBuiltin(builtin.Name, builtinArguments, call.Span);
                case NameExpr name:
                    if (specializer is not null && specializer.HasRoutine(name.Name))
                    {
                        specializer.SpecializeRoutineCall(call, name.Name, call.Arguments.Select(argument => CheckValue(argument, context)).ToArray());
                        return CheckCall(call, context);
                    }
                    if (!routines.TryGetValue(name.Name, out var globalRoutine))
                    {
                        if (!StandardLibrary.IsBuiltIn(name.Name) || OptionalLibraryModules.IsRoutine(name.Name))
                        {
                            RejectGenericArguments(call);
                            throw new BasicException(name.Span, $"Unknown routine '{name.Name}'.");
                        }
                        UsedBuiltins.Add(name.Name);
                        var argumentTypes = call.Arguments.Select(argument => CheckValue(argument, context)).ToArray();
                        if (StandardLibrary.IsTypedJsonBuiltin(name.Name))
                            return CheckTypedJsonCall(call, name.Name, argumentTypes);
                        RejectGenericArguments(call);
                        return CheckBuiltin(name.Name, argumentTypes, call.Span);
                    }
                    RejectGenericArguments(call);
                    routine = globalRoutine;
                    break;
                case MemberExpr member:
                    if (NameIs(member.Name, "New"))
                        throw new BasicException(member.Span,
                            "A base constructor call MyBase.New must be the first statement of a derived constructor.");
                    var receiverType = CheckReceiverType(member.Receiver, context);
                    if (receiverType == McpBindings.ServerType)
                        return CheckMcpCall(call, member, context);
                    if (InferenceBindings.IsType(receiverType))
                    {
                        RejectGenericArguments(call);
                        return InferenceBindings.CheckCall(receiverType, member.Name,
                            call.Arguments.Select(argument => CheckValue(argument, context)).ToArray(), call.Span);
                    }
                    if (MapBindings.IsType(receiverType))
                    {
                        RejectGenericArguments(call);
                        return MapBindings.CheckCall(receiverType, member.Name,
                            call.Arguments.Select(argument => CheckValue(argument, context)).ToArray(), call.Span);
                    }
                    if (specializer is not null && classes.TryGetValue(receiverType, out var receiverClass))
                    {
                        for (ClassInfo? owner = receiverClass; owner is not null; owner = owner.BaseClass)
                            if (specializer.HasMethod(owner.Declaration.Name, member.Name))
                            {
                                specializer.SpecializeMethodCall(call, owner.Declaration.Name,
                                    call.Arguments.Select(argument => CheckValue(argument, context)).ToArray());
                                return CheckCall(call, context);
                            }
                    }
                    if (specializer is not null && interfaces.TryGetValue(receiverType, out var receiverInterface))
                    {
                        foreach (var owner in new[] { receiverInterface.Declaration.Name }.Concat(receiverInterface.Ancestors))
                            if (specializer.HasMethod(owner, member.Name))
                            {
                                specializer.SpecializeMethodCall(call, owner,
                                    call.Arguments.Select(argument => CheckValue(argument, context)).ToArray());
                                return CheckCall(call, context);
                            }
                    }
                    if (member.Receiver is not BaseExpr && !HasDeclaredMember(receiverType, member.Name))
                    {
                        string localName = context.ModulePrefix + member.Name;
                        if (specializer is not null && specializer.HasRoutine(localName))
                        {
                            specializer.SpecializeRoutineCall(call, localName,
                                [receiverType, .. call.Arguments.Select(argument => CheckValue(argument, context))], receiverSyntax: true);
                            return CheckCall(call, context);
                        }
                        var result = CheckReceiverRoutine(call, member, receiverType, context);
                        if (result is not null)
                            return result;
                    }
                    if (DatabaseBindings.IsType(receiverType))
                    {
                        if (call.TypeArguments is { Count: > 1 })
                            throw new BasicException(call.Span, $"'{member.Name}' expects at most one type argument.");
                        string? target = call.TypeArguments is { Count: 1 } types ? ResolveType(types[0], call.Span) : null;
                        string result = DatabaseBindings.CheckCall(receiverType, member.Name,
                            call.Arguments.Select(argument => CheckValue(argument, context)).ToArray(), target,
                            type => classes.ContainsKey(type) || records.ContainsKey(type), enums.ContainsKey, call.Span);
                        if (target is not null)
                            call.BoundDatabaseMethodName = GenericTypeNames.Format(member.Name, [target]);
                        return result;
                    }
                    RejectGenericArguments(call);
                    if (receiverType == McpBindings.BinaryType)
                    {
                        var types = call.Arguments.Select(argument => CheckValue(argument, context)).ToArray();
                        if (NameIs(member.Name, "Save") && types.Length == 1 && types[0] == StringType)
                            return VoidType;
                        if (NameIs(member.Name, "ToCanvas") && types.Length == 0)
                            return UiBindings.CanvasType;
                        throw new BasicException(member.Span, "BinaryData supports Save(String) and ToCanvas().");
                    }
                    if (UiBindings.IsType(receiverType))
                        return UiBindings.CheckCall(receiverType, member.Name,
                            call.Arguments.Select(argument => CheckValue(argument, context)).ToArray(),
                            type => classes.ContainsKey(type) || interfaces.ContainsKey(type), call.Span);
                    if (TryCollectionType(receiverType, out _, out _))
                    {
                        if (IsCollectionCount(member.Name))
                            throw new BasicException(member.Span, $"Member '{member.Name}' is not a method.");
                        var signature = FindCollectionMethod(receiverType, member.Name) ??
                            throw new BasicException(member.Span, $"Collection '{receiverType}' has no method '{member.Name}'.");
                        if (signature.Parameters.Length != call.Arguments.Count)
                            throw new BasicException(call.Span, $"'{member.Name}' expects {signature.Parameters.Length} arguments, but received {call.Arguments.Count}.");
                        for (int i = 0; i < call.Arguments.Count; i++)
                        {
                            var argument = call.Arguments[i];
                            RequireAssignable(signature.Parameters[i], CheckValue(argument, context), argument.Span,
                                $"Argument {i + 1} of '{member.Name}'");
                        }
                        return signature.ReturnType == VoidType ? VoidType : ResolveType(signature.ReturnType, call.Span);
                    }
                    if (receiverType == ExceptionType && ExceptionPropertyType(member.Name) is not null)
                        throw new BasicException(member.Span, $"Member '{member.Name}' is not a method.");
                    if (receiverType == HttpResponseType)
                    {
                        if (HttpResponsePropertyType(member.Name) is not null)
                            throw new BasicException(member.Span, $"Member '{member.Name}' is not a method.");
                        if (!IsHttpResponseMethod(member.Name))
                            throw new BasicException(member.Span, $"HttpResponse has no method '{member.Name}'.");
                        if (NameIs(member.Name, "QueryValues"))
                            return call.Arguments.Count == 0 ? BasicHttpResponse.ValuesTypeName : throw new BasicException(call.Span,
                                $"'{member.Name}' expects 0 arguments, but received {call.Arguments.Count}.");
                        if (call.Arguments.Count != 1)
                            throw new BasicException(call.Span, $"'{member.Name}' expects 1 argument, but received {call.Arguments.Count}.");
                        var argument = call.Arguments[0];
                        RequireAssignable(StringType, CheckValue(argument, context), argument.Span, $"Argument 1 of '{member.Name}'");
                        return "String[]";
                    }
                    if (receiverType == PatternLibrary.MatchResultType)
                    {
                        if (!PatternLibrary.IsGroupMethod(member.Name))
                            throw new BasicException(member.Span, $"Member '{member.Name}' is not a method.");
                        if (call.Arguments.Count != 1)
                            throw new BasicException(call.Span, $"'{member.Name}' expects 1 argument, but received {call.Arguments.Count}.");
                        string keyType = CheckValue(call.Arguments[0], context);
                        if (keyType is not (IntegerType or StringType))
                            throw new BasicException(call.Span, $"'{member.Name}' expects an Integer or String group, but received {keyType}.");
                        return NullableStringType;
                    }
                    if (ResolveReferenceMember(member, context, receiverType) is not RoutineDecl method)
                        throw new BasicException(member.Span, $"Member '{member.Name}' is not a method.");
                    if (IsApiMember(method))
                    {
                        CheckArguments(method.Name, method.Parameters, call.Arguments, call.Span, context,
                            minimumArguments: ApiType.MinimumArguments(method));
                        return ReturnType(method);
                    }
                    routine = method;
                    break;
                default:
                    throw new BasicException(call.Span, "Only a routine or method can be called.");
            }

            CheckArguments(routine.Name, routine.Parameters, call.Arguments, call.Span, context);
            return ReturnType(routine);
        }

        private static void RejectGenericArguments(CallExpr call)
        {
            if (call.TypeArguments is not null)
                throw new BasicException(call.Span, "Explicit generic arguments require a generic routine or method.");
        }

        private static string PatternMemberType(MemberExpr member) =>
            PatternLibrary.PropertyType(member.Name) ??
            throw new BasicException(member.Span, $"RegexMatchResult has no property named '{member.Name}'.");

        private static string McpMemberType(MemberExpr member, string receiverType) =>
            McpBindings.PropertyType(receiverType, member.Name) ??
            throw new BasicException(member.Span, $"{receiverType} has no property named '{member.Name}'.");

        private static string InferenceMemberType(MemberExpr member, string receiverType) =>
            InferenceBindings.PropertyType(receiverType, member.Name) ??
            throw new BasicException(member.Span, $"{receiverType} has no property named '{member.Name}'.");

        private static string MapMemberType(MemberExpr member, string receiverType) =>
            MapBindings.PropertyType(receiverType, member.Name) ??
            throw new BasicException(member.Span, $"{receiverType} has no property named '{member.Name}'.");

        private static string UiMemberType(MemberExpr member, string receiverType) =>
            UiBindings.PropertyType(receiverType, member.Name) ??
            throw new BasicException(member.Span, $"{receiverType} has no property named '{member.Name}'.");

        private string CheckMcpCall(CallExpr call, MemberExpr member, Context context)
        {
            RejectGenericArguments(call);
            if (McpBindings.PropertyType(McpBindings.ServerType, member.Name) is not null)
                throw new BasicException(member.Span, $"Member '{member.Name}' is not a method.");
            int count = call.Arguments.Count;
            string operation = member.Name.ToUpperInvariant();
            string? noArgumentResult = operation switch
            {
                "CLOSE" => VoidType,
                "LISTTOOLS" => McpBindings.ToolType + "[]",
                "LISTPROMPTS" or "LISTSKILLS" => McpBindings.PromptType + "[]",
                "LISTRESOURCES" => McpBindings.ResourceType + "[]",
                _ => null
            };
            if (noArgumentResult is not null)
            {
                if (count != 0)
                    throw new BasicException(call.Span, $"'{member.Name}' expects 0 arguments, but received {count}.");
                return noArgumentResult;
            }

            if (operation is "CALLBINARY" or "READRESOURCEBINARY")
            {
                var types = call.Arguments.Select(argument => CheckValue(argument, context)).ToArray();
                bool valid = types.Length > 0 && types[0] == StringType &&
                    (types.Length == 1 || (operation == "CALLBINARY"
                        ? (types.Length == 2 && (types[1] == JsonValueType || types[1] == NothingType || types[1] == IntegerType)) ||
                            (types.Length == 3 && (types[1] == JsonValueType || types[1] == NothingType) && types[2] == IntegerType)
                        : types.Length == 2 && types[1] == IntegerType));
                if (!valid)
                    throw new BasicException(call.Span, operation == "CALLBINARY"
                        ? "CallBinary expects (String), (String, JsonValue), (String, Integer) or (String, JsonValue, Integer)."
                        : "ReadResourceBinary expects (String) or (String, Integer).");
                return McpBindings.BinaryType;
            }

            bool optionalArguments = operation is "CALL" or "CALLTEXT" or "GETPROMPT";
            if (optionalArguments || operation == "READRESOURCE")
            {
                if (count != 1 && (!optionalArguments || count != 2))
                    throw new BasicException(call.Span,
                        $"'{member.Name}' expects {(optionalArguments ? "1 or 2" : "1")} arguments, but received {count}.");
                RequireAssignable(StringType, CheckValue(call.Arguments[0], context), call.Arguments[0].Span, $"Argument 1 of '{member.Name}'");
                if (count == 2)
                    RequireAssignable(JsonValueType, CheckValue(call.Arguments[1], context), call.Arguments[1].Span, $"Argument 2 of '{member.Name}'");
                return operation == "CALLTEXT" ? StringType : JsonValueType;
            }

            // Tool names and schemas are discovered at run time. Every positional
            // expression must nevertheless have a GeoBasic type that maps to JSON.
            foreach (var argument in call.Arguments)
                ValidateJsonMappedType(CheckValue(argument, context), argument.Span);
            return StringType;
        }

        private string CheckTypedJsonCall(CallExpr call, string name, IReadOnlyList<string> argumentTypes)
        {
            if (argumentTypes.Count != 1)
                throw new BasicException(call.Span, $"'{name}' expects 1 argument, but received {argumentTypes.Count}.");

            if (NameIs(name, "JsonSerialize"))
            {
                RejectGenericArguments(call);
                ValidateJsonMappedType(argumentTypes[0], call.Span);
                call.BoundBuiltinName = "JsonSerialize";
                return StringType;
            }

            if (call.TypeArguments?.Count != 1)
                throw new BasicException(call.Span, "'JsonDeserialize' requires one explicit type argument (Of T).");
            if (argumentTypes[0] is not (StringType or JsonValueType))
                throw new BasicException(call.Span, $"'JsonDeserialize' expects String or JsonValue, but received {argumentTypes[0]}.");

            string targetType = ResolveType(call.TypeArguments[0], call.Span);
            ValidateJsonMappedType(targetType, call.Span);
            call.BoundBuiltinName = GenericTypeNames.Format("JsonDeserialize", [targetType]);
            return targetType;
        }

        private void ValidateJsonMappedType(string type, SourceSpan span)
        {
            if (type is StringType or NullableStringType or IntegerType or NullableIntegerType or DoubleType or BooleanType or DateTimeType or
                DurationType or JsonValueType or NothingType || classes.ContainsKey(type) || interfaces.ContainsKey(type) ||
                records.ContainsKey(type) || enums.ContainsKey(type))
                return;

            if (IsArray(type))
            {
                ValidateJsonMappedType(type[..^2], span);
                return;
            }

            if (TryCollectionType(type, out var name, out var arguments))
            {
                if (NameIs(name, "List"))
                {
                    ValidateJsonMappedType(arguments[0], span);
                    return;
                }
                if (arguments[0] != StringType)
                    throw new BasicException(span, "JSON object dictionaries require String keys.");
                ValidateJsonMappedType(arguments[1], span);
                return;
            }

            throw new BasicException(span, $"Type '{type}' cannot be mapped to JSON.");
        }

        private bool HasDeclaredMember(string receiverType, string name)
        {
            if (classes.TryGetValue(receiverType, out var type))
                return FindClassMember(type, name) is not null;
            if (interfaces.TryGetValue(receiverType, out var contract))
                return contract.Members.ContainsKey(name);
            if (records.TryGetValue(receiverType, out var record))
                return record.Fields.ContainsKey(name);
            if (receiverType == ExceptionType)
                return ExceptionPropertyType(name) is not null;
            if (receiverType == HttpResponseType)
                return HttpResponsePropertyType(name) is not null || IsHttpResponseMethod(name);
            if (receiverType == PatternLibrary.MatchResultType)
                return PatternLibrary.PropertyType(name) is not null || PatternLibrary.IsGroupMethod(name);
            if (receiverType == McpBindings.BinaryType)
                return McpBindings.PropertyType(receiverType, name) is not null || NameIs(name, "Save") || NameIs(name, "ToCanvas");
            if (McpBindings.IsType(receiverType))
                return McpBindings.PropertyType(receiverType, name) is not null;
            if (InferenceBindings.IsType(receiverType))
                return InferenceBindings.PropertyType(receiverType, name) is not null || InferenceBindings.HasMethod(receiverType, name);
            if (MapBindings.IsType(receiverType))
                return MapBindings.PropertyType(receiverType, name) is not null || MapBindings.HasMethod(receiverType, name);
            if (UiBindings.IsType(receiverType))
                return UiBindings.PropertyType(receiverType, name) is not null || UiBindings.HasMethod(receiverType, name);
            if (DatabaseBindings.IsType(receiverType))
                return DatabaseBindings.PropertyType(receiverType, name) is not null || DatabaseBindings.HasMethod(receiverType, name);
            if (TryPairType(receiverType, out _))
                return NameIs(name, "Key") || NameIs(name, "Value");
            if (TryCollectionType(receiverType, out _, out _))
                return IsCollectionCount(name) || FindCollectionMethod(receiverType, name) is not null;
            // Len() retains the existing strict receiver routine; Len without parentheses is the nullable property.
            return IsArray(receiverType) && NameIs(name, "Length");
        }

        private string? CheckReceiverRoutine(CallExpr call, MemberExpr member, string receiverType, Context context)
        {
            string localName = context.ModulePrefix + member.Name;
            if (routines.TryGetValue(localName, out var routine))
            {
                RejectGenericArguments(call);
                CheckArguments(routine.Name, routine.Parameters, [member.Receiver, .. call.Arguments],
                    call.Span, context, receiverType);
                call.ReceiverRoutine = new ReceiverRoutineBinding(routine.Name, false);
                return ReturnType(routine);
            }

            string builtinName = member.Name;
            if (!StandardLibrary.IsBuiltIn(builtinName))
            {
                builtinName = "Array" + member.Name;
                if (!IsArray(receiverType) || !CollectionLibrary.IsBuiltIn(builtinName))
                    return null;
            }

            ProgramLibrary.RequireProgram(builtinName, context.ModulePrefix, call.Span);
            if (context.ModulePrefix.Length == 0)
                UsedBuiltins.Add(member.Name);
            var types = new[] { receiverType }.Concat(call.Arguments.Select(argument => CheckValue(argument, context))).ToArray();
            if (StandardLibrary.IsTypedJsonBuiltin(builtinName))
            {
                string result = CheckTypedJsonCall(call, builtinName, types);
                call.ReceiverRoutine = new ReceiverRoutineBinding(call.BoundBuiltinName!, true);
                return result;
            }
            RejectGenericArguments(call);
            var resultType = CheckBuiltin(builtinName, types, call.Span);
            call.ReceiverRoutine = new ReceiverRoutineBinding(builtinName, true);
            return resultType;
        }

        private string CheckCreation(NewExpr creation, Context context)
        {
            if (specializer is not null && specializer.HasClass(creation.TypeName))
                specializer.SpecializeCreation(creation, creation.Arguments.Select(argument => CheckValue(argument, context)).ToArray());
            if (NameIs(creation.TypeName, McpBindings.ServerType))
            {
                if (creation.Arguments.Count is not (1 or 2))
                    throw new BasicException(creation.Span, $"MCPServer expects 1 or 2 arguments, but received {creation.Arguments.Count}.");
                RequireAssignable(StringType, CheckValue(creation.Arguments[0], context), creation.Arguments[0].Span, "MCPServer URL");
                if (creation.Arguments.Count == 2)
                    RequireAssignable(McpBindings.HeadersType, CheckValue(creation.Arguments[1], context), creation.Arguments[1].Span, "MCPServer headers");
                return McpBindings.ServerType;
            }
            if (NameIs(creation.TypeName, McpBindings.BinaryType))
            {
                if (creation.Arguments.Count != 2)
                    throw new BasicException(creation.Span, "BinaryData expects Base64 and MIME type arguments.");
                RequireAssignable(StringType, CheckValue(creation.Arguments[0], context), creation.Arguments[0].Span, "BinaryData Base64");
                RequireAssignable(StringType, CheckValue(creation.Arguments[1], context), creation.Arguments[1].Span, "BinaryData MIME type");
                return McpBindings.BinaryType;
            }
            if (NameIs(creation.TypeName, McpBindings.ProgramResultType))
                throw new BasicException(creation.Span, "ProgramResult cannot be constructed directly; it is returned by RunProgram.");
            if (NameIs(creation.TypeName, PatternLibrary.MatchResultType))
                throw new BasicException(creation.Span, "RegexMatchResult cannot be constructed directly; it is returned by RegexMatch.");
            if (McpBindings.IsType(creation.TypeName))
                throw new BasicException(creation.Span, $"{creation.TypeName} cannot be constructed directly; it is produced by MCP server discovery.");
            if (InferenceBindings.IsType(creation.TypeName))
                throw new BasicException(creation.Span, $"{creation.TypeName} cannot be constructed directly; use the Inference module.");
            if (MapBindings.IsType(creation.TypeName))
                throw new BasicException(creation.Span, $"{creation.TypeName} cannot be constructed directly; use the Map module.");
            if (UiBindings.CanonicalType(creation.TypeName) is { } uiType)
                return UiBindings.CheckCreation(uiType,
                    creation.Arguments.Select(argument => CheckValue(argument, context)).ToArray(), creation.Span);
            if (DatabaseBindings.CanonicalType(creation.TypeName) is { } databaseType)
                return DatabaseBindings.CheckCreation(databaseType,
                    creation.Arguments.Select(argument => CheckValue(argument, context)).ToArray(), enums.ContainsKey, creation.Span);
            if (TryPairType(creation.TypeName, out _) || NameIs(creation.TypeName, "KeyValuePair"))
                throw new BasicException(creation.Span, "KeyValuePair cannot be constructed directly; it is produced by dictionary iteration.");
            if (NameIs(creation.TypeName, ExceptionType))
            {
                if (creation.Arguments.Count != 1)
                    throw new BasicException(creation.Span, $"Exception expects 1 argument, but received {creation.Arguments.Count}.");
                var message = creation.Arguments[0];
                RequireAssignable(StringType, CheckValue(message, context), message.Span, "Exception message");
                return ExceptionType;
            }
            if (NameIs(creation.TypeName, HttpResponseType))
                throw new BasicException(creation.Span, "HttpResponse cannot be constructed directly; it is produced by an HTTP request.");
            if (TryCollectionType(creation.TypeName, out _, out _) || IsCollectionDefinition(creation.TypeName))
            {
                string collection = ResolveType(creation.TypeName, creation.Span);
                if (creation.Arguments.Count != 0)
                    throw new BasicException(creation.Span, $"Collection '{collection}' has a zero-argument constructor.");
                return collection;
            }
            if (records.TryGetValue(creation.TypeName, out var record))
            {
                if (creation.Arguments.Count != 0)
                    throw new BasicException(creation.Span, $"Value type '{record.Declaration.Name}' has a zero-argument default constructor.");
                return record.Declaration.Name;
            }

            if (interfaces.ContainsKey(creation.TypeName))
                throw new BasicException(creation.Span, $"Interface '{creation.TypeName}' cannot be instantiated.");
            if (!classes.TryGetValue(creation.TypeName, out var info))
                throw new BasicException(creation.Span, $"Unknown class '{creation.TypeName}'.");
            if (info.Declaration.IsAbstract)
                throw new BasicException(creation.Span, $"Abstract class '{info.Declaration.Name}' cannot be instantiated.");

            if (info.Declaration.IsNativeApi)
            {
                CheckApiConstructor(creation.Arguments, creation.Span, context);
                return ApiType.Name;
            }

            if (info.Members.TryGetValue("New", out var member) && member is RoutineDecl constructor)
            {
                CheckAccess(info, constructor, creation.Span, context);
                CheckArguments(info.Declaration.Name, constructor.Parameters, creation.Arguments, creation.Span, context);
            }
            else if (creation.Arguments.Count != 0)
            {
                throw new BasicException(creation.Span, $"Class '{info.Declaration.Name}' has a zero-argument default constructor.");
            }

            return info.Declaration.Name;
        }

        private void CheckApiConstructor(IReadOnlyList<Expr> arguments, SourceSpan span, Context context)
        {
            if (arguments.Count > 1)
                throw new BasicException(span, $"API expects 0 or 1 arguments, but received {arguments.Count}.");
            if (arguments.Count == 1)
                RequireAssignable(StringType, CheckValue(arguments[0], context), arguments[0].Span, "API endpoint");
        }

        private void CheckArguments(string name, IReadOnlyList<Parameter> parameters,
            IReadOnlyList<Expr> arguments, SourceSpan span, Context context, string? receiverType = null,
            int? minimumArguments = null)
        {
            int minimum = minimumArguments ?? parameters.Count;
            if (arguments.Count < minimum || arguments.Count > parameters.Count)
            {
                string expectation = minimum == parameters.Count ? $"{parameters.Count}" : $"{minimum} to {parameters.Count}";
                throw new BasicException(span, $"'{name}' expects {expectation} arguments, but received {arguments.Count}.");
            }

            bool closure = name.Contains(ClosureExpr.AdapterPrefix, StringComparison.Ordinal);
            for (var index = 0; index < arguments.Count; index++)
            {
                var parameter = parameters[index];
                var argument = arguments[index];
                string actualType = index == 0 && receiverType is not null ? receiverType : CheckValue(argument, context);
                string subject = closure ? $"Closure capture '{parameter.Name}'" : $"Argument '{parameter.Name}' of '{name}'";
                RequireAssignable(ResolveType(parameter.TypeName, parameter.Span), actualType,
                    argument.Span, subject);
            }
        }

        private string CheckUnary(UnaryExpr unary, Context context)
        {
            var operand = CheckValue(unary.Operand, context);
            if (NameIs(unary.Operator, "Not") && operand == BooleanType)
                return BooleanType;
            if (unary.Operator is "+" or "-" && (IsNumeric(operand) || operand == DurationType))
                return operand;

            throw new BasicException(unary.Span, $"Operator '{unary.Operator}' does not accept {operand}.");
        }

        private string CheckBinary(BinaryExpr binary, Context context)
        {
            var left = CheckValue(binary.Left, context);
            var right = CheckValue(binary.Right, context);
            var op = binary.Operator.ToUpperInvariant();

            switch (op)
            {
                case "AND" or "OR" when left == BooleanType && right == BooleanType:
                    return BooleanType;
                case "&" when left == StringType && right == StringType:
                    return StringType;
                case "+" when left == DateTimeType && right == DurationType ||
                    left == DurationType && right == DateTimeType:
                case "-" when left == DateTimeType && right == DurationType:
                    return DateTimeType;
                case "-" when left == DateTimeType && right == DateTimeType:
                case "+" or "-" when left == DurationType && right == DurationType:
                    return DurationType;
                case "+" or "-" or "*" or "/" when CanCombineNumbers(left, right):
                    if (left == DecimalType || right == DecimalType)
                        return DecimalType;
                    return op == "/" || left == DoubleType || right == DoubleType ? DoubleType : IntegerType;
                case "\\" or "MOD" when left == IntegerType && right == IntegerType:
                    return IntegerType;
                case "=" or "<>" when IsAssignable(left, right) || IsAssignable(right, left):
                    return BooleanType;
                case "<" or "<=" or ">" or ">=" when
                    CanCombineNumbers(left, right) ||
                    (left == right && left is StringType or DateTimeType or DurationType):
                    return BooleanType;
                default:
                    throw new BasicException(binary.Span, $"Operator '{binary.Operator}' does not accept {left} and {right}.");
            }
        }
    }
}
