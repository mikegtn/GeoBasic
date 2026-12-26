using System.Reflection;
using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed class ClrClassUnsupportedException : Exception;

/// <summary>Emits CLR method bodies for verified, confined class graphs.</summary>
internal sealed partial class ClrClassEmitter
{
    private readonly ClrClassPlan plan;
    private readonly ILGenerator il;
    private readonly ClassDecl? owner;
    private readonly Type returnType;
    private readonly int contextArgument;
    private readonly Stack<Dictionary<string, LocalBuilder>> scopes = new();
    private readonly HashSet<LocalBuilder> nonNullLocals = [];

    private ClrClassEmitter(ClrClassPlan plan, ILGenerator il, ClassDecl? owner, Type returnType, int parameterCount)
    {
        this.plan = plan;
        this.il = il;
        this.owner = owner;
        this.returnType = returnType;
        contextArgument = parameterCount + (owner is null ? 0 : 1);
        scopes.Push(new(StringComparer.OrdinalIgnoreCase));
    }

    internal static void EmitRoutine(ClrClassPlan plan, ILGenerator il, RoutineDecl routine, ClassDecl? owner)
    {
        var result = routine.ReturnType is null ? typeof(void) : plan.ResolveType(routine.ReturnType);
        var emitter = new ClrClassEmitter(plan, il, owner, result, routine.Parameters.Count);
        if (owner is null)
            emitter.MarkFault(routine.Span);
        emitter.DeclareParameters(routine.Parameters);
        emitter.EmitStatements(routine.Body);
        // Static checking ensures every function path returns a value. This
        // terminator also gives unreachable code a well-formed IL method end.
        if (result != typeof(void))
            emitter.LoadDefault(result);
        il.Emit(OpCodes.Ret);
    }

    internal static void EmitConstructor(ClrClassPlan plan, ILGenerator il, ClassDecl owner, RoutineDecl? declaration)
    {
        var parameters = declaration?.Parameters ?? [];
        var emitter = new ClrClassEmitter(plan, il, owner, typeof(void), parameters.Count);
        emitter.DeclareParameters(parameters);
        var body = declaration?.Body ?? [];
        var explicitBase = body.FirstOrDefault() is ExprStmt { Expression: CallExpr
            { Callee: MemberExpr { Receiver: BaseExpr, Name: var name } } call } &&
            name.Equals("New", StringComparison.OrdinalIgnoreCase) ? call : null;

        il.Emit(OpCodes.Ldarg_0);
        if (owner.BaseTypeName is { } baseType)
        {
            var baseDeclaration = plan.ResolveConstructorDeclaration(baseType);
            emitter.EmitArguments(explicitBase?.Arguments ?? [], baseDeclaration?.Parameters ?? []);
            emitter.LoadContext();
            il.Emit(OpCodes.Call, plan.ResolveConstructor(baseType));
        }
        else
        {
            if (explicitBase is not null)
                throw new ClrClassUnsupportedException();
            il.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        }
        emitter.EmitStatements(explicitBase is null ? body : body.Skip(1));
        il.Emit(OpCodes.Ret);
    }

    private static MethodInfo ContextMethod(string name) => typeof(ClrClassFaultContext).GetMethod(name)!;

    private void LoadContext() => il.Emit(OpCodes.Ldarg, (short)contextArgument);

    private void MarkFault(SourceSpan span)
    {
        LoadContext();
        il.Emit(OpCodes.Ldc_I4, plan.Location(span));
        il.Emit(OpCodes.Stfld, typeof(ClrClassFaultContext).GetField(nameof(ClrClassFaultContext.Location))!);
    }

    private void DeclareParameters(IReadOnlyList<Parameter> parameters)
    {
        for (int i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            var local = Declare(parameter.Name, plan.ResolveType(parameter.TypeName));
            il.Emit(OpCodes.Ldarg, (short)(i + (owner is null ? 0 : 1)));
            il.Emit(OpCodes.Stloc, local);
        }
    }

    private LocalBuilder Declare(string name, Type type)
    {
        if (type == typeof(void))
            throw new ClrClassUnsupportedException();
        var local = il.DeclareLocal(type);
        if (!scopes.Peek().TryAdd(name, local))
            throw new ClrClassUnsupportedException();
        return local;
    }

    private LocalBuilder Find(string name)
    {
        foreach (var scope in scopes)
            if (scope.TryGetValue(name, out var local))
                return local;
        throw new ClrClassUnsupportedException();
    }

    private void EnterScope() => scopes.Push(new(StringComparer.OrdinalIgnoreCase));
    private void ExitScope() => scopes.Pop();

    private void EmitStatements(IEnumerable<Stmt> statements)
    {
        foreach (var statement in statements)
            EmitStatement(statement);
    }

    private void EmitScoped(IEnumerable<Stmt> statements)
    {
        // A scoped body may execute conditionally or repeatedly. Start each
        // body with no facts about the preceding path, and do not merge its
        // facts into subsequent statements. Only straight-line checks prove
        // that a stable local reference is nonnull.
        nonNullLocals.Clear();
        EnterScope();
        EmitStatements(statements);
        ExitScope();
        nonNullLocals.Clear();
    }

    private void EmitStatement(Stmt statement)
    {
        switch (statement)
        {
            case DimStmt declaration:
            {
                if (declaration.Initializer is { } initializer)
                {
                    Type? actual = EmitExpression(initializer);
                    var type = declaration.TypeName is { } name ? plan.ResolveType(name) :
                        declaration.InferredType is { } inferred ? plan.ResolveType(inferred) :
                        actual ?? throw new ClrClassUnsupportedException();
                    ConvertValue(actual, type);
                    bool nonnull = IsKnownNonNull(initializer);
                    var local = Declare(declaration.Name, type);
                    il.Emit(OpCodes.Stloc, local);
                    if (nonnull)
                        nonNullLocals.Add(local);
                }
                else
                {
                    var type = plan.ResolveType(declaration.TypeName ?? throw new ClrClassUnsupportedException());
                    LoadDefault(type);
                    il.Emit(OpCodes.Stloc, Declare(declaration.Name, type));
                }
                break;
            }
            case AssignStmt { Target: NameExpr name } assign:
            {
                var local = Find(name.Name);
                ConvertValue(EmitExpression(assign.Value), local.LocalType);
                il.Emit(OpCodes.Stloc, local);
                if (IsKnownNonNull(assign.Value))
                    nonNullLocals.Add(local);
                else
                    nonNullLocals.Remove(local);
                break;
            }
            case AssignStmt { Target: MemberExpr member } assign:
            {
                var field = plan.Field(member);
                EmitMemberReceiver(member.Receiver);
                ConvertValue(EmitExpression(assign.Value), field.FieldType);
                il.Emit(OpCodes.Stfld, field);
                break;
            }
            case AssignStmt { Target: IndexExpr index } assign:
            {
                EmitIndexWrite(index, assign.Value);
                break;
            }
            case ExprStmt { Expression: CallExpr call }:
                if (EmitCall(call) != typeof(void))
                    il.Emit(OpCodes.Pop);
                break;
            case ReturnStmt { Value: { } value }:
                if (returnType == typeof(void))
                    throw new ClrClassUnsupportedException();
                ConvertValue(EmitExpression(value), returnType);
                il.Emit(OpCodes.Ret);
                break;
            case ReturnStmt { Value: null } when returnType == typeof(void):
                il.Emit(OpCodes.Ret);
                break;
            case IfStmt conditional:
                nonNullLocals.Clear();
                EmitIf(conditional);
                nonNullLocals.Clear();
                break;
            case WhileStmt loop:
                nonNullLocals.Clear();
                EmitWhile(loop);
                nonNullLocals.Clear();
                break;
            case ForStmt loop:
                nonNullLocals.Clear();
                EmitFor(loop);
                nonNullLocals.Clear();
                break;
            case ForEachStmt loop:
                nonNullLocals.Clear();
                EmitForEach(loop);
                nonNullLocals.Clear();
                break;
            case ExitStmt exit:
                il.Emit(OpCodes.Br, loops.First(loop => loop.Kind == exit.Loop).Exit);
                break;
            case ContinueStmt next:
                il.Emit(OpCodes.Br, loops.First(loop => loop.Kind == next.Loop).Next);
                break;
            default:
                throw new ClrClassUnsupportedException();
        }
    }

    private void LoadDefault(Type type)
    {
        if (type == typeof(long))
            il.Emit(OpCodes.Ldc_I8, 0L);
        else if (type == typeof(double))
            il.Emit(OpCodes.Ldc_R8, 0d);
        else if (type == typeof(bool))
            il.Emit(OpCodes.Ldc_I4_0);
        else if (type == typeof(string))
            il.Emit(OpCodes.Ldstr, string.Empty);
        else if (IsReference(type))
            il.Emit(OpCodes.Ldnull);
        else
            throw new ClrClassUnsupportedException();
    }

    private static bool IsReference(Type? type) => type is null ||
        type != typeof(long) && type != typeof(double) && type != typeof(bool) && type != typeof(void);

    private static bool IsNumber(Type? type) => type == typeof(long) || type == typeof(double);

    private static void Require(Type? actual, Type expected)
    {
        if (actual != expected)
            throw new ClrClassUnsupportedException();
    }

    private void ConvertValue(Type? actual, Type expected)
    {
        if (actual == expected || IsReference(actual) && IsReference(expected))
            return;
        if (actual == typeof(long) && expected == typeof(double))
        {
            il.Emit(OpCodes.Conv_R8);
            return;
        }
        throw new ClrClassUnsupportedException();
    }
}
