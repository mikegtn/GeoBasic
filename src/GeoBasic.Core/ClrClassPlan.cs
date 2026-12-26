using System.Reflection;
using System.Reflection.Emit;

namespace GeoBasic.Core;

/// <summary>
/// Closed class and collection graph of a verified CLR routine. Every instance
/// is created within the generated invocation, and only scalar BASIC values
/// cross its boundary.
/// </summary>
internal sealed class ClrClassPlan
{
    private const int MaxClasses = 64;
    private const int MaxRoutines = 256;
    private const int MaxSyntaxNodes = 32_768;
    private const int MaxRoutineNodes = 4_096;
    private const int MaxSyntaxDepth = 128;
    private const int MaxNestedDepth = 48;

    private sealed class RoutineNode(ClassDecl? owner, RoutineDecl? routine)
    {
        internal ClassDecl? Owner { get; } = owner;
        internal RoutineDecl? Routine { get; } = routine;
        internal List<CallTarget> Calls { get; } = [];
        internal HashSet<RoutineNode> Edges { get; } = new(ReferenceEqualityComparer.Instance);
        internal int SyntaxNodes { get; set; }
        internal bool ContainsLoop { get; set; }
    }

    private readonly record struct CallTarget(string Type, string Name, bool Constructor, bool BaseAccess);

    private sealed class ClassInfo(ClassDecl declaration)
    {
        internal ClassDecl Declaration { get; } = declaration;
        internal Dictionary<string, FieldBuilder> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, MethodBuilder> Methods { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, RoutineNode> Routines { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal RoutineNode Constructor { get; set; } = null!;
        internal ConstructorBuilder ConstructorBuilder { get; set; } = null!;
        internal TypeBuilder Builder { get; set; } = null!;
    }

    private readonly Dictionary<string, ClassDecl> available;
    private readonly Func<ClassDecl, RoutineDecl, bool>? verified;
    private readonly Func<string, bool>? isUnshadowedBuiltin;
    private readonly Dictionary<string, ClassInfo> classes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<ClassInfo> pending = new();
    private readonly List<RoutineNode> nodes = [];
    private readonly List<SourceSpan> locations = [];
    private readonly Dictionary<SourceSpan, int> locationIndexes = [];
    private readonly RoutineNode entry;
    private int syntaxNodes;
    private bool allocatesConfinedStorage;
    private bool observesDictionaryOrder;

    private ClrClassPlan(RoutineDecl routine, IReadOnlyDictionary<string, ClassDecl> classes,
        Func<ClassDecl, RoutineDecl, bool>? verified, Func<string, bool>? isUnshadowedBuiltin)
    {
        available = new Dictionary<string, ClassDecl>(classes, StringComparer.OrdinalIgnoreCase);
        this.verified = verified;
        this.isUnshadowedBuiltin = isUnshadowedBuiltin;
        entry = AddNode(null, routine);
    }

    internal int MaximumNestedDepth { get; private set; }
    internal SourceSpan[] Locations => locations.ToArray();

    internal static ClrClassPlan Create(RoutineDecl routine, IReadOnlyDictionary<string, ClassDecl> classes,
        Func<ClassDecl, RoutineDecl, bool>? verified, Func<string, bool>? isUnshadowedBuiltin)
    {
        var plan = new ClrClassPlan(routine, classes, verified, isUnshadowedBuiltin);
        if (routine.VirtualKind != VirtualKind.None || routine.TypeParameters is { Count: > 0 } ||
            routine.Parameters.Any(parameter => !IsScalar(parameter.TypeName)) ||
            routine.ReturnType is not null && !IsScalar(routine.ReturnType))
            throw new ClrClassUnsupportedException();

        plan.VisitRoutine(plan.entry);
        while (plan.pending.TryDequeue(out var info))
            plan.VisitClass(info);
        if (!plan.allocatesConfinedStorage)
            throw new ClrClassUnsupportedException();
        plan.CheckCallGraph();
        return plan;
    }

    private static bool IsScalar(string? type) => type?.ToUpperInvariant() is
        "INTEGER" or "BOOLEAN" or "DOUBLE" or "STRING";

    private static bool TryScalarCollection(string? type, out string definition, out IReadOnlyList<string> arguments)
    {
        definition = string.Empty;
        arguments = [];
        if (type is null || !GenericTypeNames.TryParse(type, out definition, out arguments))
            return false;
        return (definition.Equals("List", StringComparison.OrdinalIgnoreCase) && arguments.Count == 1 ||
                definition.Equals("Dictionary", StringComparison.OrdinalIgnoreCase) && arguments.Count == 2) &&
            arguments.All(IsScalar);
    }

    private static bool IsScalarList(string? type) => TryScalarCollection(type, out var definition, out _) &&
        definition.Equals("List", StringComparison.OrdinalIgnoreCase);

    private ClassInfo RequireClass(string type)
    {
        if (classes.TryGetValue(type, out var info))
            return info;
        if (classes.Count >= MaxClasses || !available.TryGetValue(type, out var declaration) ||
            declaration.IsNativeApi || declaration.TypeParameters is { Count: > 0 } || declaration.Interfaces.Count != 0)
            throw new ClrClassUnsupportedException();
        info = new ClassInfo(declaration);
        classes.Add(type, info);
        pending.Enqueue(info);
        return info;
    }

    private void RequireType(string? type, bool allowNothing = false, bool allowVoid = false)
    {
        if (IsScalar(type))
            return;
        if (allowNothing && string.Equals(type, "Nothing", StringComparison.OrdinalIgnoreCase) ||
            allowVoid && string.Equals(type, "Void", StringComparison.OrdinalIgnoreCase))
            return;
        if (type is null)
            throw new ClrClassUnsupportedException();
        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            var element = type[..^2];
            // BASIC arrays remain one-dimensional. Native String[] construction
            // explicitly fills fresh elements with the BASIC empty string.
            if (element.EndsWith("[]", StringComparison.Ordinal))
                throw new ClrClassUnsupportedException();
            RequireType(element);
            return;
        }
        if (TryScalarCollection(type, out _, out _))
            return;
        RequireClass(type);
    }

    private RoutineNode AddNode(ClassDecl? owner, RoutineDecl? routine)
    {
        if (nodes.Count >= MaxRoutines)
            throw new ClrClassUnsupportedException();
        var node = new RoutineNode(owner, routine);
        nodes.Add(node);
        return node;
    }

    private void VisitClass(ClassInfo info)
    {
        var declaration = info.Declaration;
        if (declaration.BaseTypeName is { } baseName)
            RequireClass(baseName);
        RoutineDecl? constructor = null;
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case FieldDecl field when field.VirtualKind == VirtualKind.None:
                    RequireFieldType(field.TypeName);
                    break;
                case PropertyDecl { Getter: null, Setter: null, IsReadOnly: false, VirtualKind: VirtualKind.None } property:
                    RequireFieldType(property.TypeName);
                    break;
                case RoutineDecl routine when string.Equals(routine.Name, "New", StringComparison.OrdinalIgnoreCase):
                    if (constructor is not null || routine.ReturnType is not null || routine.VirtualKind != VirtualKind.None)
                        throw new ClrClassUnsupportedException();
                    constructor = routine;
                    break;
                case RoutineDecl routine:
                {
                    if (routine.VirtualKind == VirtualKind.Abstract && (!declaration.IsAbstract || routine.Body.Count != 0))
                        throw new ClrClassUnsupportedException();
                    var method = AddNode(declaration, routine);
                    if (!info.Routines.TryAdd(routine.Name, method))
                        throw new ClrClassUnsupportedException();
                    VisitRoutine(method);
                    break;
                }
                default:
                    throw new ClrClassUnsupportedException();
            }
        }

        info.Constructor = AddNode(declaration, constructor);
        VisitRoutine(info.Constructor, constructor: true);
    }

    private void RequireFieldType(string type)
    {
        // BASIC initializes *all* fields before the base constructor runs,
        // including fields seen through overridable calls. CLR zero defaults match
        // BASIC except String; keep such layouts on the canonical representation.
        if (string.Equals(type, "String", StringComparison.OrdinalIgnoreCase))
            throw new ClrClassUnsupportedException();
        RequireType(type);
    }

    private void VisitRoutine(RoutineNode node, bool constructor = false)
    {
        var routine = node.Routine;
        if (routine is not null)
        {
            if (routine.TypeParameters is { Count: > 0 } ||
                node.Owner is { } owner && routine.VirtualKind != VirtualKind.Abstract && verified is not null && !verified(owner, routine))
                throw new ClrClassUnsupportedException();
            foreach (var parameter in routine.Parameters)
                RequireType(parameter.TypeName);
            if (routine.ReturnType is { } result)
                RequireType(result);
            if (routine.VirtualKind == VirtualKind.Abstract)
                return;
        }

        var body = routine?.Body ?? [];
        int start = 0;
        if (constructor && node.Owner?.BaseTypeName is { } baseName)
        {
            node.Calls.Add(new CallTarget(baseName, "New", Constructor: true, BaseAccess: true));
            // The checker binds base constructor arguments in their own scope and
            // leaves the explicit MyBase.New invocation itself unannotated.
            if (body.FirstOrDefault() is ExprStmt { Expression: CallExpr
                { Callee: MemberExpr { Receiver: BaseExpr, Name: var name } } baseCall } &&
                string.Equals(name, "New", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var argument in baseCall.Arguments)
                    VisitExpr(node, argument, 0);
                start = 1;
            }
        }

        for (int i = start; i < body.Count; i++)
            VisitStmt(node, body[i], 0);
    }

    private void CountNode(RoutineNode node, int depth)
    {
        if (++syntaxNodes > MaxSyntaxNodes || ++node.SyntaxNodes > MaxRoutineNodes || depth > MaxSyntaxDepth)
            throw new ClrClassUnsupportedException();
    }

    private void VisitStmt(RoutineNode node, Stmt statement, int depth)
    {
        CountNode(node, depth);
        switch (statement)
        {
            case DimStmt declaration:
                RequireType(declaration.TypeName ?? declaration.InferredType ?? declaration.Initializer?.CheckedType);
                VisitOptional(declaration.Initializer);
                break;
            case AssignStmt assignment:
                // A BASIC list assignment captures the element cell before the
                // RHS runs. A native List<T> stores by captured numeric position
                // instead. These are equivalent only when the RHS cannot shift
                // or remove that cell through a call or constructor.
                if (assignment.Target is IndexExpr index && IsScalarList(index.Receiver.CheckedType) &&
                    !IsNonMutatingExpression(assignment.Value))
                    throw new ClrClassUnsupportedException();
                Visit(assignment.Target);
                Visit(assignment.Value);
                break;
            case ExprStmt { Expression: CallExpr call }:
                Visit(call);
                break;
            case ReturnStmt returned:
                VisitOptional(returned.Value);
                break;
            case IfStmt conditional:
                Visit(conditional.Condition);
                Statements(conditional.Then);
                Statements(conditional.Else);
                break;
            case WhileStmt loop:
                node.ContainsLoop = true;
                Visit(loop.Condition);
                Statements(loop.Body);
                break;
            case ForStmt loop:
                node.ContainsLoop = true;
                if (loop.TypeName is { } type)
                    RequireType(type);
                Visit(loop.Start);
                Visit(loop.End);
                VisitOptional(loop.Step);
                Statements(loop.Body);
                break;
            case ForEachStmt loop:
                node.ContainsLoop = true;
                if (loop.Collection.CheckedType is not { } collection ||
                    !collection.EndsWith("[]", StringComparison.Ordinal) && !IsScalarList(collection))
                    throw new ClrClassUnsupportedException();
                RequireType(loop.TypeName ?? loop.InferredType);
                Visit(loop.Collection);
                Statements(loop.Body);
                break;
            case ExitStmt or ContinueStmt:
                break;
            default:
                // Print, host effects, exception handlers and asynchronous boundaries
                // need the canonical runtime. There is no partial native execution.
                throw new ClrClassUnsupportedException();
        }

        void Visit(Expr expression) => VisitExpr(node, expression, depth + 1);
        void VisitOptional(Expr? expression)
        {
            if (expression is not null)
                Visit(expression);
        }
        void Statements(IReadOnlyList<Stmt> statements)
        {
            foreach (var child in statements)
                VisitStmt(node, child, depth + 1);
        }
    }

    // Admitted operators, indexing, casts and field reads cannot mutate a
    // collection. Calls and object creation remain conservative barriers even
    // when their current implementation appears to be side-effect-free.
    internal static bool IsNonMutatingExpression(Expr expression, int depth = 0)
    {
        if (depth > MaxSyntaxDepth)
            return false;
        return expression switch
        {
            LiteralExpr or NameExpr or BaseExpr => true,
            UnaryExpr unary => Safe(unary.Operand),
            BinaryExpr binary => Safe(binary.Left) && Safe(binary.Right),
            MemberExpr member => Safe(member.Receiver),
            IndexExpr index => Safe(index.Receiver) && Safe(index.Index),
            CastExpr cast => Safe(cast.Value),
            NewArrayExpr array => Safe(array.Length),
            _ => false
        };

        bool Safe(Expr child) => IsNonMutatingExpression(child, depth + 1);
    }

    private void VisitExpr(RoutineNode node, Expr expression, int depth)
    {
        CountNode(node, depth);
        RequireType(expression.CheckedType, allowNothing: true, allowVoid: expression is CallExpr);
        switch (expression)
        {
            case LiteralExpr or NameExpr or BaseExpr:
                break;
            case UnaryExpr unary:
                Visit(unary.Operand);
                break;
            case BinaryExpr binary:
                Visit(binary.Left);
                Visit(binary.Right);
                break;
            case IndexExpr index:
                if (index.Receiver.CheckedType is not { } indexed ||
                    !indexed.EndsWith("[]", StringComparison.Ordinal) && !TryScalarCollection(indexed, out _, out _))
                    throw new ClrClassUnsupportedException();
                Visit(index.Receiver);
                Visit(index.Index);
                break;
            case MemberExpr member:
                if (member.Receiver.CheckedType is not { } receiver || member.IsNullableArrayLength)
                    throw new ClrClassUnsupportedException();
                bool isLength = member.Name.Equals("Length", StringComparison.OrdinalIgnoreCase);
                bool isCount = member.Name.Equals("Count", StringComparison.OrdinalIgnoreCase);
                if (!available.ContainsKey(receiver) && !(receiver.EndsWith("[]", StringComparison.Ordinal) && isLength) &&
                    !(TryScalarCollection(receiver, out _, out _) && (isLength || isCount)))
                    throw new ClrClassUnsupportedException();
                Visit(member.Receiver);
                break;
            case CallExpr call when TryGetStringBuiltin(call, out var name, out var arguments):
                foreach (var argument in arguments)
                    Visit(argument);
                allocatesConfinedStorage |= name.Equals("Split", StringComparison.OrdinalIgnoreCase);
                break;
            case CallExpr { Callee: MemberExpr member, ReceiverRoutine: null, BoundBuiltinName: null } call
                when call.TypeArguments is not { Count: > 0 }:
                if (member.Receiver.CheckedType is not { } receiverType ||
                    string.Equals(member.Name, "New", StringComparison.OrdinalIgnoreCase))
                    throw new ClrClassUnsupportedException();
                if (TryScalarCollection(receiverType, out var definition, out _))
                {
                    ValidateCollectionCall(definition, member.Name);
                    Visit(member.Receiver);
                    foreach (var argument in call.Arguments)
                        Visit(argument);
                    break;
                }
                RequireClass(receiverType);
                Visit(member.Receiver);
                foreach (var argument in call.Arguments)
                    Visit(argument);
                node.Calls.Add(new CallTarget(receiverType, member.Name, Constructor: false, BaseAccess: member.Receiver is BaseExpr));
                break;
            case NewExpr creation:
                if (TryScalarCollection(creation.TypeName, out _, out _))
                {
                    if (creation.Arguments.Count != 0)
                        throw new ClrClassUnsupportedException();
                    allocatesConfinedStorage = true;
                    break;
                }
                if (RequireClass(creation.TypeName).Declaration.IsAbstract)
                    throw new ClrClassUnsupportedException();
                allocatesConfinedStorage = true;
                foreach (var argument in creation.Arguments)
                    Visit(argument);
                node.Calls.Add(new CallTarget(creation.TypeName, "New", Constructor: true, BaseAccess: false));
                break;
            case NewArrayExpr array:
                RequireType(array.ElementType + "[]");
                Visit(array.Length);
                allocatesConfinedStorage = true;
                break;
            case CastExpr cast:
                RequireClass(cast.TypeName);
                Visit(cast.Value);
                break;
            default:
                throw new ClrClassUnsupportedException();
        }

        void Visit(Expr child) => VisitExpr(node, child, depth + 1);
    }

    // Only builtins with trusted binding metadata (including the execution's
    // unshadowed name resolution) are eligible. User routines remain ordinary calls.
    internal bool TryGetStringBuiltin(CallExpr call, out string name, out IReadOnlyList<Expr> arguments)
    {
        arguments = call.Arguments;
        name = string.Empty;
        if (call.TypeArguments is { Count: > 0 })
            return false;

        if (call.Callee is MemberExpr member && call.ReceiverRoutine is { IsBuiltin: true } binding)
        {
            name = binding.Name;
            arguments = [member.Receiver, .. call.Arguments];
        }
        else if (call.ReceiverRoutine is not null)
            return false;
        else if (call.BoundBuiltinName is { } bound)
            name = bound;
        else if (call.Callee is BuiltinNameExpr builtin)
            name = builtin.Name;
        else if (call.Callee is NameExpr plain && isUnshadowedBuiltin?.Invoke(plain.Name) == true)
            name = plain.Name;

        return name.ToUpperInvariant() is "LEN" or "TOSTR" or "LEFT" or "RIGHT" or "MID" or
            "TRIM" or "UCASE" or "LCASE" or "INSTR" or "INSTRANY" or "INSTRNOTANY" or "REPLACE" or "SPLIT" or "JOIN" or
            "URLENCODE" or "URLDECODE" or "CHARCODE" or "CHARFROMCODE" or "CHARISLETTER" or "CHARISDIGIT" or "CHARISWHITESPACE";
    }

    private void ValidateCollectionCall(string definition, string name)
    {
        string operation = name.ToUpperInvariant();
        if (definition.Equals("List", StringComparison.OrdinalIgnoreCase))
        {
            if (operation is not ("ADD" or "APPEND" or "INSERT" or "REMOVEAT" or "REMOVE" or
                "CONTAINS" or "INDEXOF" or "CLEAR" or "TOARRAY"))
                throw new ClrClassUnsupportedException();
        }
        else
        {
            if (operation is not ("ADD" or "CONTAINSKEY" or "REMOVE" or "CLEAR" or "KEYS" or "VALUES"))
                throw new ClrClassUnsupportedException();
            // Order is observable through Keys and Values even after removal
            // and reinsertion. Alias analysis would be required to specialize
            // individual dictionaries, so all dictionaries in this closed
            // graph use the ordered BCL type in the presence of either call.
            observesDictionaryOrder |= operation is "KEYS" or "VALUES";
        }
    }

    private ClassInfo Class(string type) => classes.TryGetValue(type, out var info)
        ? info : throw new ClrClassUnsupportedException();

    private IEnumerable<ClassInfo> Ancestors(string type)
    {
        for (var info = Class(type); ; info = Class(info.Declaration.BaseTypeName!))
        {
            yield return info;
            if (info.Declaration.BaseTypeName is null)
                yield break;
        }
    }

    private RoutineNode FindRoutine(string type, string name)
    {
        foreach (var info in Ancestors(type))
            if (info.Routines.TryGetValue(name, out var routine))
                return routine;
        throw new ClrClassUnsupportedException();
    }

    private bool IsAssignableTo(string actual, string expected) => Ancestors(actual).Any(info =>
        string.Equals(info.Declaration.Name, expected, StringComparison.OrdinalIgnoreCase));

    private void CheckCallGraph()
    {
        foreach (var node in nodes)
        {
            foreach (var call in node.Calls)
            {
                if (call.Constructor)
                {
                    node.Edges.Add(Class(call.Type).Constructor);
                    continue;
                }
                var target = FindRoutine(call.Type, call.Name);
                if (call.BaseAccess || target.Routine!.VirtualKind == VirtualKind.None)
                {
                    if (target.Routine!.VirtualKind == VirtualKind.Abstract)
                        throw new ClrClassUnsupportedException();
                    node.Edges.Add(target);
                    continue;
                }

                // Only generated objects can ever arrive here. Include every concrete
                // compatible generated layout, even targets from otherwise dead branches.
                foreach (var candidate in classes.Values)
                {
                    if (candidate.Declaration.IsAbstract || !IsAssignableTo(candidate.Declaration.Name, call.Type))
                        continue;
                    var implementation = FindRoutine(candidate.Declaration.Name, call.Name);
                    if (implementation.Routine!.VirtualKind == VirtualKind.Abstract)
                        throw new ClrClassUnsupportedException();
                    node.Edges.Add(implementation);
                }
            }
        }

        var active = new HashSet<RoutineNode>(ReferenceEqualityComparer.Instance);
        var depths = new Dictionary<RoutineNode, int>(ReferenceEqualityComparer.Instance);
        foreach (var node in nodes)
            Depth(node, 0);
        MaximumNestedDepth = depths[entry];

        int Depth(RoutineNode node, int level)
        {
            if (level > MaxNestedDepth)
                throw new ClrClassUnsupportedException();
            if (depths.TryGetValue(node, out int existing))
                return existing;
            if (!active.Add(node))
                throw new ClrClassUnsupportedException();
            int maximum = 0;
            foreach (var target in node.Edges)
                maximum = Math.Max(maximum, 1 + Depth(target, level + 1));
            if (maximum > MaxNestedDepth)
                throw new ClrClassUnsupportedException();
            active.Remove(node);
            depths.Add(node, maximum);
            return maximum;
        }
    }

    // Registry used only after closed-graph and call-depth verification complete.
    internal Type ResolveType(string? name)
    {
        if (name is null || string.Equals(name, "Void", StringComparison.OrdinalIgnoreCase))
            return typeof(void);
        if (TryScalarCollection(name, out var definition, out var arguments))
        {
            Type generic = definition.Equals("List", StringComparison.OrdinalIgnoreCase) ? typeof(List<>) :
                observesDictionaryOrder ? typeof(OrderedDictionary<,>) : typeof(Dictionary<,>);
            return generic.MakeGenericType(arguments.Select(ResolveType).ToArray());
        }
        return name.ToUpperInvariant() switch
        {
            "INTEGER" => typeof(long),
            "BOOLEAN" => typeof(bool),
            "DOUBLE" => typeof(double),
            "STRING" => typeof(string),
            "NOTHING" => typeof(object),
            _ when name.EndsWith("[]", StringComparison.Ordinal) => ResolveType(name[..^2]).MakeArrayType(),
            _ => Class(name).Builder
        };
    }

    internal ClassDecl ResolveClass(string type) => Class(type).Declaration;

    internal FieldInfo ResolveField(string staticType, string name)
    {
        foreach (var info in Ancestors(staticType))
            if (info.Fields.TryGetValue(name, out var field))
                return field;
        throw new ClrClassUnsupportedException();
    }

    internal FieldInfo Field(MemberExpr member) => ResolveField(member.Receiver.CheckedType ??
        throw new ClrClassUnsupportedException(), member.Name);

    internal MethodInfo ResolveMethod(string staticType, string name)
    {
        foreach (var info in Ancestors(staticType))
            if (info.Methods.TryGetValue(name, out var method))
                return method;
        throw new ClrClassUnsupportedException();
    }

    internal MethodInfo Method(CallExpr call) => call.Callee is MemberExpr member
        ? ResolveMethod(member.Receiver.CheckedType ?? throw new ClrClassUnsupportedException(), member.Name)
        : throw new ClrClassUnsupportedException();

    internal RoutineDecl ResolveMethodDeclaration(string staticType, string name) => FindRoutine(staticType, name).Routine!;
    internal RoutineDecl? ResolveConstructorDeclaration(string type) => Class(type).Constructor.Routine;
    internal ConstructorInfo ResolveConstructor(string type) => Class(type).ConstructorBuilder;
    internal IEnumerable<FieldInfo> DeclaredFields(string type) => Class(type).Fields.Values;

    internal int Location(SourceSpan span)
    {
        if (!locationIndexes.TryGetValue(span, out int index))
        {
            index = locations.Count;
            locations.Add(span);
            locationIndexes.Add(span, index);
        }
        return index;
    }

    internal Type[] ParameterTypes(RoutineDecl? declaration) =>
        [.. (declaration?.Parameters ?? []).Select(parameter => ResolveType(parameter.TypeName)), typeof(ClrClassFaultContext)];

    internal (MethodInfo Entry, IReadOnlyDictionary<string, Type> GeneratedTypes) Emit(ModuleBuilder module)
    {
        // Define types parent-first and all member signatures before any body, so
        // ordinary method bodies may refer to later declarations.
        var ordered = classes.Values.OrderBy(info => Ancestors(info.Declaration.Name).Count()).ToArray();
        for (int i = 0; i < ordered.Length; i++)
        {
            var info = ordered[i];
            var declaration = info.Declaration;
            var parent = declaration.BaseTypeName is { } baseName ? Class(baseName).Builder : typeof(object);
            var attrs = TypeAttributes.Class | TypeAttributes.BeforeFieldInit;
            if (declaration.IsAbstract)
                attrs |= TypeAttributes.Abstract;
            else if (!ordered.Any(candidate => string.Equals(candidate.Declaration.BaseTypeName,
                declaration.Name, StringComparison.OrdinalIgnoreCase)))
                attrs |= TypeAttributes.Sealed;
            info.Builder = module.DefineType("GeoBasic.Generated.Class" + i, attrs, parent);
        }

        foreach (var info in ordered)
        {
            // Only verified BASIC can operate on these confined, non-public types.
            foreach (var member in info.Declaration.Members)
            {
                string? type = member switch
                {
                    FieldDecl field => field.TypeName,
                    PropertyDecl property => property.TypeName,
                    _ => null
                };
                if (type is not null)
                    info.Fields.Add(member.Name, info.Builder.DefineField(member.Name, ResolveType(type), FieldAttributes.Public));
            }

            info.ConstructorBuilder = info.Builder.DefineConstructor(MethodAttributes.Public,
                CallingConventions.Standard, ParameterTypes(info.Constructor.Routine));
            if (SmallLeaf(info.Constructor, allowBaseConstructor: true))
                info.ConstructorBuilder.SetImplementationFlags(MethodImplAttributes.AggressiveInlining);

            foreach (var method in info.Routines.Values)
            {
                var routine = method.Routine!;
                var attrs = MethodAttributes.Public | MethodAttributes.HideBySig;
                if (routine.VirtualKind != VirtualKind.None)
                    attrs |= MethodAttributes.Virtual;
                if (routine.VirtualKind is VirtualKind.Overridable or VirtualKind.Abstract)
                    attrs |= MethodAttributes.NewSlot;
                if (routine.VirtualKind == VirtualKind.Abstract)
                    attrs |= MethodAttributes.Abstract;
                var builder = info.Builder.DefineMethod(routine.Name, attrs, ResolveType(routine.ReturnType), ParameterTypes(routine));
                info.Methods.Add(routine.Name, builder);
                if (routine.VirtualKind == VirtualKind.Overrides)
                    info.Builder.DefineMethodOverride(builder, ResolveMethod(info.Declaration.BaseTypeName!, routine.Name));
                if (routine.VirtualKind != VirtualKind.Abstract && SmallLeaf(method))
                    builder.SetImplementationFlags(MethodImplAttributes.AggressiveInlining);
            }
        }

        foreach (var info in ordered)
        {
            ClrClassEmitter.EmitConstructor(this, info.ConstructorBuilder.GetILGenerator(), info.Declaration, info.Constructor.Routine);
            foreach (var method in info.Routines.Values)
                if (method.Routine!.VirtualKind != VirtualKind.Abstract)
                    ClrClassEmitter.EmitRoutine(this, info.Methods[method.Routine.Name].GetILGenerator(), method.Routine, info.Declaration);
        }

        var entryBuilder = module.DefineType("GeoBasic.Generated.Entry", TypeAttributes.Abstract | TypeAttributes.Sealed);
        var entryMethod = entryBuilder.DefineMethod("Run", MethodAttributes.Public | MethodAttributes.Static,
            ResolveType(entry.Routine!.ReturnType), ParameterTypes(entry.Routine));
        ClrClassEmitter.EmitRoutine(this, entryMethod.GetILGenerator(), entry.Routine, owner: null);

        var generated = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in ordered)
            generated.Add(info.Declaration.Name, info.Builder.CreateTypeInfo()!.AsType());
        var executable = entryBuilder.CreateTypeInfo()!.AsType();
        return (executable.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!, generated);
    }

    private static bool SmallLeaf(RoutineNode node, bool allowBaseConstructor = false) =>
        !node.ContainsLoop && node.SyntaxNodes <= 64 &&
        node.Calls.All(call => allowBaseConstructor && call.Constructor && call.BaseAccess);
}
