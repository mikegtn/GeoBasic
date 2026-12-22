using System.Reflection;
using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed partial class ClrClassEmitter
{
    private static bool IsClrList(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

    private static bool IsOrderedClrDictionary(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(OrderedDictionary<,>);

    private static bool IsClrDictionary(Type type) =>
        IsOrderedClrDictionary(type) || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>);

    private static bool IsClrCollection(Type type) => IsClrList(type) || IsClrDictionary(type);

    private static string DictionaryHelper(Type type, string operation) =>
        (IsOrderedClrDictionary(type) ? "Ordered" : "Dictionary") + operation;

    private static MethodInfo CollectionMethod(string name, params Type[] types)
    {
        var method = typeof(ClrCollectionRuntime).GetMethod(name) ?? throw new ClrClassUnsupportedException();
        return types.Length == 0 ? method : method.MakeGenericMethod(types);
    }

    private void LoadCollectionSpan(SourceSpan span)
    {
        LoadContext();
        il.Emit(OpCodes.Ldc_I4, plan.Location(span));
    }

    private Type EmitIndexRead(IndexExpr index)
    {
        var element = EmitIndexAddress(index, writing: false, out var container);
        if (container.IsArray)
            il.Emit(OpCodes.Ldelem, element);
        else if (IsGuardedSpan(container))
            il.Emit(OpCodes.Ldobj, element);
        else if (IsClrList(container))
            il.Emit(OpCodes.Callvirt, container.GetProperty("Item")!.GetMethod!);
        else
        {
            LoadCollectionSpan(index.Span);
            il.Emit(OpCodes.Call, CollectionMethod(DictionaryHelper(container, "Get"), container.GetGenericArguments()));
        }
        return element;
    }

    private void EmitIndexWrite(IndexExpr index, Expr value)
    {
        if (TryEmitDictionaryCompoundAssignment(index, value))
            return;
        var element = EmitIndexAddress(index, writing: true, out var container);
        ConvertValue(EmitExpression(value), element);
        if (container.IsArray)
            il.Emit(OpCodes.Stelem, element);
        else if (IsGuardedSpan(container))
            il.Emit(OpCodes.Stobj, element);
        else if (IsClrList(container))
            // The plan has proved that the RHS cannot structurally mutate a
            // list. Consequently the captured index still denotes its cell.
            il.Emit(OpCodes.Callvirt, container.GetProperty("Item")!.SetMethod!);
        else
        {
            LoadCollectionSpan(index.Span);
            il.Emit(OpCodes.Call, CollectionMethod(DictionaryHelper(container, "Set"), container.GetGenericArguments()));
        }
    }

    private bool TryEmitDictionaryCompoundAssignment(IndexExpr target, Expr value)
    {
        if (target.Receiver is not NameExpr receiver || receiver.Name.Equals("Me", StringComparison.OrdinalIgnoreCase) ||
            value is not BinaryExpr { Left: IndexExpr read } binary || read.Receiver is not NameExpr readReceiver ||
            !receiver.Name.Equals(readReceiver.Name, StringComparison.OrdinalIgnoreCase) || !SameStableKey(target.Index, read.Index) ||
            !ClrClassPlan.IsNonMutatingExpression(binary.Right))
            return false;

        var container = Find(receiver.Name).LocalType;
        if (!IsClrDictionary(container) || IsOrderedClrDictionary(container))
            return false;

        // Only numeric operators use a direct existing-slot reference. Other
        // assignments retain the normal capture, RHS evaluation, and set path.
        string operation = binary.Operator.ToUpperInvariant();
        var arguments = container.GetGenericArguments();
        var element = arguments[1];
        if (!IsNumber(element) || operation is not ("+" or "-" or "*" or "/" or "\\" or "MOD") ||
            !IsNumber(plan.ResolveType(binary.Right.CheckedType)))
            return false;

        EmitIndexAddress(target, writing: true, out _);
        // The target is already null-checked and its normalized key captured.
        // The identical RHS read must still find an existing key before the
        // remaining RHS executes, with the original RHS source position.
        LoadCollectionSpan(read.Span);
        il.Emit(OpCodes.Call, CollectionMethod("DictionaryExistingValueAddress", arguments));
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldobj, element);
        var right = EmitExpression(binary.Right)!;
        var result = EmitNumericBinary(binary, operation, element, right);
        ConvertValue(result, element);
        // No calls/constructors may structurally mutate the dictionary before
        // this write. Any RHS fault occurs before stobj, just as normal Set.
        il.Emit(OpCodes.Stobj, element);
        return true;
    }

    private static bool SameStableKey(Expr left, Expr right) => (left, right) switch
    {
        (NameExpr a, NameExpr b) => a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase),
        (LiteralExpr a, LiteralExpr b) => Equals(a.Value, b.Value),
        _ => false
    };

    private Type EmitCollectionCall(Type receiver, MemberExpr member, CallExpr call)
    {
        var arguments = receiver.GetGenericArguments();
        var operation = member.Name.ToUpperInvariant();
        if (operation == "CLEAR")
        {
            RequireArgumentCount(call, 0);
            il.Emit(OpCodes.Callvirt, receiver.GetMethod("Clear", Type.EmptyTypes)!);
            return typeof(void);
        }

        if (IsClrList(receiver))
        {
            var element = arguments[0];
            switch (operation)
            {
                case "ADD":
                case "APPEND":
                    RequireArgumentCount(call, 1);
                    ConvertValue(EmitExpression(call.Arguments[0]), element);
                    LoadCollectionSpan(call.Span);
                    il.Emit(OpCodes.Call, CollectionMethod("ListAdd", element));
                    return typeof(void);
                case "INSERT":
                    RequireArgumentCount(call, 2);
                    Require(EmitExpression(call.Arguments[0]), typeof(long));
                    ConvertValue(EmitExpression(call.Arguments[1]), element);
                    LoadCollectionSpan(call.Span);
                    il.Emit(OpCodes.Call, CollectionMethod("ListInsert", element));
                    return typeof(void);
                case "REMOVEAT":
                    RequireArgumentCount(call, 1);
                    Require(EmitExpression(call.Arguments[0]), typeof(long));
                    LoadCollectionSpan(call.Span);
                    il.Emit(OpCodes.Call, CollectionMethod("ListRemoveAt", element));
                    return typeof(void);
                case "CONTAINS":
                case "INDEXOF":
                case "REMOVE":
                    RequireArgumentCount(call, 1);
                    ConvertValue(EmitExpression(call.Arguments[0]), element);
                    il.Emit(OpCodes.Call, CollectionMethod(operation switch
                    {
                        "CONTAINS" => "ListContains",
                        "INDEXOF" => "ListIndexOf",
                        _ => "ListRemove"
                    }, element));
                    return operation == "INDEXOF" ? typeof(long) : typeof(bool);
                case "TOARRAY":
                    RequireArgumentCount(call, 0);
                    il.Emit(OpCodes.Callvirt, receiver.GetMethod("ToArray", Type.EmptyTypes)!);
                    return element.MakeArrayType();
                default:
                    throw new ClrClassUnsupportedException();
            }
        }

        switch (operation)
        {
            case "ADD":
                RequireArgumentCount(call, 2);
                ConvertValue(EmitExpression(call.Arguments[0]), arguments[0]);
                ConvertValue(EmitExpression(call.Arguments[1]), arguments[1]);
                LoadCollectionSpan(call.Span);
                il.Emit(OpCodes.Call, CollectionMethod(DictionaryHelper(receiver, "Add"), arguments));
                return typeof(void);
            case "CONTAINSKEY":
            case "REMOVE":
                RequireArgumentCount(call, 1);
                ConvertValue(EmitExpression(call.Arguments[0]), arguments[0]);
                LoadCollectionSpan(call.Span);
                il.Emit(OpCodes.Call, CollectionMethod(DictionaryHelper(receiver,
                    operation == "CONTAINSKEY" ? "ContainsKey" : "Remove"), arguments));
                return typeof(bool);
            case "KEYS" or "VALUES" when IsOrderedClrDictionary(receiver):
                RequireArgumentCount(call, 0);
                il.Emit(OpCodes.Call, CollectionMethod(operation == "KEYS" ? "OrderedKeys" : "OrderedValues", arguments));
                return arguments[operation == "KEYS" ? 0 : 1].MakeArrayType();
            default:
                throw new ClrClassUnsupportedException();
        }
    }

    private static void RequireArgumentCount(CallExpr call, int count)
    {
        if (call.Arguments.Count != count)
            throw new ClrClassUnsupportedException();
    }
}
