using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed partial class ClrClassEmitter
{
    private sealed record GuardedRange(LocalBuilder Counter, IReadOnlyList<LocalBuilder> Receivers);

    private GuardedRange? guardedRange;

    // The normal checked path is always retained. A pre-loop guard establishes
    // bounds only for stable named locals over a monotonic, step-one iteration.
    private void EmitGuardedFor(ForStmt loop, LocalBuilder counter, LocalBuilder end, Label slow, Label done)
    {
        if (TryEmitReservedDictionaryFor(loop, counter, end, slow, done))
            return;
        if (FindGuardedReceivers(loop) is not { Count: > 0 } receivers)
            return;

        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Blt, slow);
        foreach (var receiver in receivers)
        {
            il.Emit(OpCodes.Ldloc, receiver);
            il.Emit(OpCodes.Brfalse, slow);
            il.Emit(OpCodes.Ldloc, end);
            il.Emit(OpCodes.Ldloc, receiver);
            if (receiver.LocalType.IsArray)
                il.Emit(OpCodes.Ldlen);
            else
                il.Emit(OpCodes.Callvirt, receiver.LocalType.GetProperty("Count")!.GetMethod!);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Bge, slow);
        }

        var test = il.DefineLabel();
        il.MarkLabel(test);
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldloc, end);
        il.Emit(OpCodes.Bgt, done);

        var previous = guardedRange;
        guardedRange = new GuardedRange(counter, receivers);
        try
        {
            EmitScoped(loop.Body);
        }
        finally
        {
            guardedRange = previous;
        }

        // The guard proves end < a nonnegative CLR length/count, so this
        // unchanged monotonic counter cannot overflow its Integer storage.
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, counter);
        il.Emit(OpCodes.Br, test);
    }

    // One Add of the unchanged induction variable per iteration produces
    // distinct Integer keys. A bounded reservation on an empty dictionary
    // proves both uniqueness and count limits for the complete fast path.
    private bool TryEmitReservedDictionaryFor(ForStmt loop, LocalBuilder counter, LocalBuilder end,
        Label slow, Label done)
    {
        if (loop.Body is not [ExprStmt { Expression: CallExpr
            { Callee: MemberExpr { Receiver: NameExpr receiver, Name: var member },
              Arguments: [NameExpr key, var value] } }] ||
            !member.Equals("Add", StringComparison.OrdinalIgnoreCase) ||
            receiver.Name.Equals("Me", StringComparison.OrdinalIgnoreCase) ||
            !key.Name.Equals(loop.Variable, StringComparison.OrdinalIgnoreCase) ||
            !ReferenceEquals(Find(key.Name), counter) ||
            !ClrClassPlan.IsNonMutatingExpression(value))
            return false;

        var dictionary = Find(receiver.Name);
        Type type = dictionary.LocalType;
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Dictionary<,>))
            return false;
        Type[] arguments = type.GetGenericArguments();
        if (arguments[0] != typeof(long))
            return false;

        // The loop's endpoints have already been evaluated and its counter
        // initialized. The guard neither evaluates the value nor faults on an
        // empty iteration, null receiver, prior contents or excessive range.
        il.Emit(OpCodes.Ldloc, dictionary);
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldloc, end);
        il.Emit(OpCodes.Call, CollectionMethod(nameof(ClrCollectionRuntime.TryPrepareDictionaryRange), arguments[1]));
        il.Emit(OpCodes.Brfalse, slow);

        var test = il.DefineLabel();
        il.MarkLabel(test);
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldloc, end);
        il.Emit(OpCodes.Bgt, done);
        il.Emit(OpCodes.Ldloc, dictionary);
        il.Emit(OpCodes.Ldloc, counter);
        ConvertValue(EmitExpression(value), arguments[1]);
        il.Emit(OpCodes.Callvirt, type.GetMethod("Add", arguments)!);

        // The guard excludes an end of Int64.MaxValue. The body cannot change
        // the counter, receiver or dictionary, apart from its one insertion.
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, counter);
        il.Emit(OpCodes.Br, test);
        return true;
    }

    private bool TryEmitGuardedIndex(IndexExpr expression, out Type container, out Type element)
    {
        container = typeof(void);
        element = typeof(void);
        if (guardedRange is null || expression.Receiver is not NameExpr receiver || expression.Index is not NameExpr index ||
            !ReferenceEquals(Find(index.Name), guardedRange.Counter))
            return false;

        var receiverLocal = Find(receiver.Name);
        if (!guardedRange.Receivers.Contains(receiverLocal))
            return false;

        // Both reads are side-effect-free, and the guard established that the
        // receiver stays non-null with constant shape throughout the loop.
        container = receiverLocal.LocalType;
        element = container.IsArray ? container.GetElementType()! : container.GetGenericArguments()[0];
        il.Emit(OpCodes.Ldloc, receiverLocal);
        il.Emit(OpCodes.Ldloc, guardedRange.Counter);
        il.Emit(OpCodes.Conv_I4);
        return true;
    }

    private IReadOnlyList<LocalBuilder>? FindGuardedReceivers(ForStmt loop)
    {
        const int maximumDuplicatedNodes = 96;
        const int maximumReceivers = 4;
        int remaining = maximumDuplicatedNodes;
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!loop.Body.All(VisitStatement) || changed.Contains(loop.Variable))
            return null;

        var receivers = new List<LocalBuilder>();
        foreach (var name in candidates)
        {
            // Includes declarations, to exclude even branch-local shadowing.
            if (changed.Contains(name))
                continue;
            var receiver = Find(name);
            if (receiver.LocalType.IsArray || IsClrList(receiver.LocalType))
                receivers.Add(receiver);
            if (receivers.Count > maximumReceivers)
                return null;
        }
        return receivers;

        bool VisitStatement(Stmt statement)
        {
            if (--remaining < 0)
                return false;
            switch (statement)
            {
                case DimStmt declaration:
                    changed.Add(declaration.Name);
                    return declaration.Initializer is null || VisitExpression(declaration.Initializer);
                case AssignStmt assignment:
                    if (assignment.Target is NameExpr target)
                        changed.Add(target.Name);
                    return VisitExpression(assignment.Target) && VisitExpression(assignment.Value);
                case IfStmt conditional:
                    return VisitExpression(conditional.Condition) && conditional.Then.All(VisitStatement) && conditional.Else.All(VisitStatement);
                case ReturnStmt returned:
                    return returned.Value is null || VisitExpression(returned.Value);
                default:
                    // No calls, nested loops or unrecognised statements. In
                    // particular, list structural mutation must be impossible.
                    return false;
            }
        }

        bool VisitExpression(Expr expression)
        {
            if (--remaining < 0)
                return false;
            switch (expression)
            {
                case LiteralExpr or NameExpr or BaseExpr:
                    return true;
                case UnaryExpr unary:
                    return VisitExpression(unary.Operand);
                case BinaryExpr binary:
                    return VisitExpression(binary.Left) && VisitExpression(binary.Right);
                case MemberExpr member:
                    return VisitExpression(member.Receiver);
                case IndexExpr indexed:
                    if (indexed.Receiver is NameExpr receiver && !receiver.Name.Equals("Me", StringComparison.OrdinalIgnoreCase) &&
                        indexed.Index is NameExpr index && index.Name.Equals(loop.Variable, StringComparison.OrdinalIgnoreCase))
                        candidates.Add(receiver.Name);
                    return VisitExpression(indexed.Receiver) && VisitExpression(indexed.Index);
                case CastExpr cast:
                    return VisitExpression(cast.Value);
                default:
                    // Method calls and constructors can affect aliased storage;
                    // no such expressions qualify for the guarded version.
                    return false;
            }
        }
    }
}
