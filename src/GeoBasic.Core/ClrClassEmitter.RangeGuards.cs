using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace GeoBasic.Core;

internal sealed partial class ClrClassEmitter
{
    private sealed record GuardedRange(LocalBuilder Counter, LocalBuilder Index,
        IReadOnlyDictionary<LocalBuilder, LocalBuilder> Receivers);

    private GuardedRange? guardedRange;

    // The checked path remains available when runtime bounds or the static
    // stability proof fail. A successful guard admits an int induction local,
    // a CLR exclusive limit and stable array/list storage for the body.
    private void EmitGuardedFor(ForStmt loop, LocalBuilder counter, LocalBuilder end, Label slow, Label done)
    {
        if (TryEmitReservedDictionaryFor(loop, counter, end, slow, done) ||
            TryEmitReservedListFor(loop, counter, end, slow, done))
            return;
        if (FindGuardedReceivers(loop) is not { Count: > 0 } receivers)
            return;

        // On an empty iteration the control variable retains its start value,
        // without narrowing or evaluating any of the body receivers.
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldloc, end);
        il.Emit(OpCodes.Bgt, done);
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Blt, slow);
        il.Emit(OpCodes.Ldloc, end);
        il.Emit(OpCodes.Ldc_I8, (long)int.MaxValue - 1);
        il.Emit(OpCodes.Bgt, slow);

        var index = il.DeclareLocal(typeof(int));
        var limit = il.DeclareLocal(typeof(int));
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Stloc, index);
        il.Emit(OpCodes.Ldloc, end);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, limit);

        var storage = new Dictionary<LocalBuilder, LocalBuilder>();
        foreach (var receiver in receivers)
        {
            il.Emit(OpCodes.Ldloc, receiver);
            il.Emit(OpCodes.Brfalse, slow);
            if (receiver.LocalType.IsArray)
            {
                storage.Add(receiver, receiver);
                il.Emit(OpCodes.Ldloc, limit);
                il.Emit(OpCodes.Ldloc, receiver);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
            }
            else
            {
                // This body's proof excludes all calls, constructors and local
                // receiver reassignments, so list backing storage cannot
                // change. GeoBasic iteration takes a snapshot.
                Type element = receiver.LocalType.GetGenericArguments()[0];
                var span = il.DeclareLocal(typeof(Span<>).MakeGenericType(element));
                storage.Add(receiver, span);
                il.Emit(OpCodes.Ldloc, receiver);
                il.Emit(OpCodes.Call, typeof(CollectionsMarshal).GetMethod(nameof(CollectionsMarshal.AsSpan))!.MakeGenericMethod(element));
                il.Emit(OpCodes.Stloc, span);
                il.Emit(OpCodes.Ldloc, limit);
                il.Emit(OpCodes.Ldloca, span);
                il.Emit(OpCodes.Call, span.LocalType.GetProperty(nameof(Span<long>.Length))!.GetMethod!);
            }
            il.Emit(OpCodes.Bgt, slow);
        }

        var body = il.DefineLabel();
        var test = il.DefineLabel();
        il.Emit(OpCodes.Br, test);
        il.MarkLabel(body);
        // Keep the original Integer variable synchronized before any BASIC
        // expression runs, including an early Return from the loop body.
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Conv_U8);
        il.Emit(OpCodes.Stloc, counter);
        var previous = guardedRange;
        guardedRange = new GuardedRange(counter, index, storage);
        try
        {
            EmitScoped(loop.Body);
        }
        finally
        {
            guardedRange = previous;
        }
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, index);
        il.MarkLabel(test);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldloc, limit);
        il.Emit(OpCodes.Blt, body);

        // The ordinary step-one loop retains end+1 after completing. This is
        // representable as int and Integer under the established bounds.
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Conv_U8);
        il.Emit(OpCodes.Stloc, counter);
        il.Emit(OpCodes.Br, done);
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

    // A single nonmutating Add or Append per iteration can reserve the exact
    // number of items while preserving the normal receiver-before-RHS order.
    private bool TryEmitReservedListFor(ForStmt loop, LocalBuilder counter, LocalBuilder end,
        Label slow, Label done)
    {
        if (loop.Body is not [ExprStmt { Expression: CallExpr
            { Callee: MemberExpr { Receiver: NameExpr receiver, Name: var member },
              Arguments: [var value] } }] ||
            !(member.Equals("Add", StringComparison.OrdinalIgnoreCase) ||
              member.Equals("Append", StringComparison.OrdinalIgnoreCase)) ||
            receiver.Name.Equals("Me", StringComparison.OrdinalIgnoreCase) ||
            !ClrClassPlan.IsNonMutatingExpression(value))
            return false;
        var list = Find(receiver.Name);
        Type type = list.LocalType;
        if (!IsClrList(type))
            return false;
        Type element = type.GetGenericArguments()[0];
        il.Emit(OpCodes.Ldloc, list);
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldloc, end);
        il.Emit(OpCodes.Call, CollectionMethod(nameof(ClrCollectionRuntime.TryPrepareListRange), element));
        il.Emit(OpCodes.Brfalse, slow);

        var test = il.DefineLabel();
        il.MarkLabel(test);
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldloc, end);
        il.Emit(OpCodes.Bgt, done);
        il.Emit(OpCodes.Ldloc, list);
        ConvertValue(EmitExpression(value), element);
        il.Emit(OpCodes.Callvirt, type.GetMethod(nameof(List<long>.Add), [element])!);
        il.Emit(OpCodes.Ldloc, counter);
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, counter);
        il.Emit(OpCodes.Br, test);
        return true;
    }

    private static bool IsGuardedSpan(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Span<>);

    private bool TryEmitGuardedIndex(IndexExpr expression, out Type container, out Type element)
    {
        container = typeof(void);
        element = typeof(void);
        if (guardedRange is null || expression.Receiver is not NameExpr receiver || expression.Index is not NameExpr index ||
            !ReferenceEquals(Find(index.Name), guardedRange.Counter))
            return false;

        var receiverLocal = Find(receiver.Name);
        if (!guardedRange.Receivers.TryGetValue(receiverLocal, out var storage))
            return false;

        container = storage.LocalType;
        element = container.IsArray ? container.GetElementType()! : container.GetGenericArguments()[0];
        if (container.IsArray)
        {
            il.Emit(OpCodes.Ldloc, storage);
            il.Emit(OpCodes.Ldloc, guardedRange.Index);
        }
        else
        {
            // Capture the managed element reference before evaluating a RHS.
            // The span remains valid throughout the nonmutating-body guard.
            il.Emit(OpCodes.Ldloca, storage);
            il.Emit(OpCodes.Ldloc, guardedRange.Index);
            il.Emit(OpCodes.Call, container.GetProperty("Item")!.GetMethod!);
        }
        return true;
    }

    private IReadOnlyList<LocalBuilder>? FindGuardedReceivers(ForStmt loop)
    {
        const int maximumDuplicatedNodes = 96;
        const int maximumReceivers = 4;
        int remaining = maximumDuplicatedNodes;
        bool mayMutateLists = false;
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
            if (receiver.LocalType.IsArray || !mayMutateLists && IsClrList(receiver.LocalType))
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
                case ExprStmt expression:
                    return VisitExpression(expression.Expression);
                case IfStmt conditional:
                    return VisitExpression(conditional.Condition) && conditional.Then.All(VisitStatement) && conditional.Else.All(VisitStatement);
                case ReturnStmt returned:
                    return returned.Value is null || VisitExpression(returned.Value);
                default:
                    // Nested loops or unrecognized control flow cannot enter
                    // this guarded body.
                    return false;
            }
        }

        bool VisitExpression(Expr expression)
        {
            if (--remaining < 0)
                return false;
            switch (expression)
            {
                case LiteralExpr or NameExpr or BaseExpr or BuiltinNameExpr:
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
                case NewArrayExpr array:
                    return VisitExpression(array.Length);
                case CallExpr call:
                    // Confined calls take their arguments by value. They may
                    // structurally mutate a list but cannot change a local
                    // array binding or its length.
                    mayMutateLists = true;
                    return VisitExpression(call.Callee) && call.Arguments.All(VisitExpression);
                case NewExpr creation:
                    mayMutateLists = true;
                    return creation.Arguments.All(VisitExpression);
                default:
                    return false;
            }
        }
    }
}
