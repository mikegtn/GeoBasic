using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed partial class ClrClassEmitter
{
    private Type? EmitExpression(Expr expression)
    {
        switch (expression)
        {
            case LiteralExpr { Value: long integer }:
                il.Emit(OpCodes.Ldc_I8, integer);
                return typeof(long);
            case LiteralExpr { Value: bool flag }:
                il.Emit(flag ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                return typeof(bool);
            case LiteralExpr { Value: double number }:
                il.Emit(OpCodes.Ldc_R8, number);
                return typeof(double);
            case LiteralExpr { Value: string value }:
                il.Emit(OpCodes.Ldstr, value);
                return typeof(string);
            case LiteralExpr { Value: null }:
                il.Emit(OpCodes.Ldnull);
                return null;
            case NameExpr { Name: var name } when name.Equals("Me", StringComparison.OrdinalIgnoreCase):
                if (owner is null)
                    throw new ClrClassUnsupportedException();
                il.Emit(OpCodes.Ldarg_0);
                return plan.ResolveType(owner.Name);
            case BaseExpr:
                if (owner?.BaseTypeName is not { } baseType)
                    throw new ClrClassUnsupportedException();
                il.Emit(OpCodes.Ldarg_0);
                return plan.ResolveType(baseType);
            case NameExpr name:
                var local = Find(name.Name);
                il.Emit(OpCodes.Ldloc, local);
                return local.LocalType;
            case MemberExpr member:
                return EmitMember(member);
            case IndexExpr index:
                return EmitIndexRead(index);
            case CallExpr call:
                return EmitCall(call);
            case NewExpr creation:
                var createdType = plan.ResolveType(creation.TypeName);
                if (IsClrCollection(createdType))
                {
                    if (creation.Arguments.Count != 0)
                        throw new ClrClassUnsupportedException();
                    il.Emit(OpCodes.Newobj, createdType.GetConstructor(Type.EmptyTypes)!);
                    return createdType;
                }
                EmitArguments(creation.Arguments, plan.ResolveConstructorDeclaration(creation.TypeName)?.Parameters ?? []);
                LoadContext();
                il.Emit(OpCodes.Newobj, plan.ResolveConstructor(creation.TypeName));
                return plan.ResolveType(creation.TypeName);
            case NewArrayExpr array:
                return EmitNewArray(array);
            case CastExpr { IsTry: true } cast:
                if (!IsReference(EmitExpression(cast.Value)))
                    throw new ClrClassUnsupportedException();
                var target = plan.ResolveType(cast.TypeName);
                if (!IsReference(target))
                    throw new ClrClassUnsupportedException();
                il.Emit(OpCodes.Isinst, target);
                return target;
            case UnaryExpr unary:
                return EmitUnary(unary);
            case BinaryExpr binary:
                return EmitBinary(binary);
            default:
                throw new ClrClassUnsupportedException();
        }
    }

    private Type EmitNewArray(NewArrayExpr array)
    {
        var element = plan.ResolveType(array.ElementType);
        // String[] has a language-specific empty-string default.
        if (element == typeof(string))
        {
            Require(EmitExpression(array.Length), typeof(long));
            LoadContext();
            il.Emit(OpCodes.Ldc_I4, plan.Location(array.Span));
            il.Emit(OpCodes.Call, CollectionMethod("NewStringArray"));
            return typeof(string[]);
        }
        LoadContext();
        Require(EmitExpression(array.Length), typeof(long));
        il.Emit(OpCodes.Ldc_I4, plan.Location(array.Span));
        il.Emit(OpCodes.Call, ContextMethod("CheckArrayLength"));
        il.Emit(OpCodes.Newarr, element);
        return element.MakeArrayType();
    }

    private Type EmitMember(MemberExpr member)
    {
        var type = EmitMemberReceiver(member.Receiver);
        if (type.IsArray && member.Name.Equals("Length", StringComparison.OrdinalIgnoreCase) && !member.IsNullableArrayLength)
        {
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I8);
            return typeof(long);
        }
        if (IsClrCollection(type) && (member.Name.Equals("Length", StringComparison.OrdinalIgnoreCase) ||
            member.Name.Equals("Count", StringComparison.OrdinalIgnoreCase)))
        {
            il.Emit(OpCodes.Callvirt, type.GetProperty("Count")!.GetMethod!);
            il.Emit(OpCodes.Conv_I8);
            return typeof(long);
        }
        var field = plan.Field(member);
        il.Emit(OpCodes.Ldfld, field);
        return field.FieldType;
    }

    private Type EmitMemberReceiver(Expr receiver)
    {
        var type = EmitExpression(receiver);
        if (type is null || !IsReference(type) || type == typeof(string))
            throw new ClrClassUnsupportedException();
        CheckReceiverNotNull(receiver, "NullMember");
        return type;
    }

    private bool IsKnownNonNull(Expr expression) => expression switch
    {
        NewExpr or NewArrayExpr or BaseExpr => true,
        NameExpr name => name.Name.Equals("Me", StringComparison.OrdinalIgnoreCase) ||
            nonNullLocals.Contains(Find(name.Name)),
        _ => false
    };

    private void CheckReceiverNotNull(Expr receiver, string fault)
    {
        if (IsKnownNonNull(receiver))
            return;
        CheckNotNull(fault, receiver.Span);
        // Native routines pass references by value; no admitted invocation
        // can change a caller's local slot. Field and element reads can still
        // change via aliases and are deliberately not recorded as facts.
        if (receiver is NameExpr name)
            nonNullLocals.Add(Find(name.Name));
    }

    private void CheckNotNull(string fault, SourceSpan span)
    {
        var nonnull = il.DefineLabel();
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Brtrue, nonnull);
        il.Emit(OpCodes.Pop);
        EmitExplicitFault(fault, span);
        il.MarkLabel(nonnull);
    }

    private void EmitExplicitFault(string method, SourceSpan span)
    {
        MarkFault(span);
        LoadContext();
        il.Emit(OpCodes.Ldc_I4, plan.Location(span));
        il.Emit(OpCodes.Call, ContextMethod(method));
        il.Emit(OpCodes.Throw);
    }

    private Type EmitIndexAddress(IndexExpr expression, bool writing, out Type container)
    {
        if (TryEmitGuardedIndex(expression, out container, out var guardedElement))
            return guardedElement;
        var type = EmitExpression(expression.Receiver);
        if (type is null || !type.IsArray && !IsClrCollection(type))
            throw new ClrClassUnsupportedException();
        container = type;
        // Capture and null-check the receiver before evaluating the subscript.
        CheckReceiverNotNull(expression.Receiver, "NullIndex");
        var captured = il.DeclareLocal(type);
        il.Emit(OpCodes.Stloc, captured);
        if (IsClrDictionary(type))
        {
            var arguments = type.GetGenericArguments();
            il.Emit(OpCodes.Ldloc, captured);
            ConvertValue(EmitExpression(expression.Index), arguments[0]);
            if (writing)
            {
                // A dictionary lvalue captures a validated key, not an element
                // reference. Resolve it afresh only after the RHS succeeds.
                LoadCollectionSpan(expression.Span);
                il.Emit(OpCodes.Call, CollectionMethod("DictionaryKey", arguments[0]));
            }
            return arguments[1];
        }
        var index = IntegerTemporary(expression.Index);
        il.Emit(OpCodes.Ldloc, captured);
        if (type.IsArray)
        {
            LoadContext();
            il.Emit(OpCodes.Ldloc, captured);
            il.Emit(OpCodes.Ldloc, index);
            il.Emit(OpCodes.Ldc_I4, plan.Location(expression.Span));
            il.Emit(OpCodes.Call, ContextMethod("CheckArrayIndex"));
            return type.GetElementType()!;
        }
        var element = type.GetGenericArguments()[0];
        il.Emit(OpCodes.Ldloc, captured);
        il.Emit(OpCodes.Ldloc, index);
        il.Emit(OpCodes.Ldc_I4_0);
        LoadCollectionSpan(expression.Span);
        il.Emit(OpCodes.Call, CollectionMethod("ListIndex", element));
        return element;
    }

    private Type EmitCall(CallExpr call)
    {
        if (plan.TryGetStringBuiltin(call, out var name, out var arguments))
            return EmitStringBuiltin(call, name, arguments);
        if (call.Callee is not MemberExpr member || call.ReceiverRoutine is not null ||
            call.BoundBuiltinName is not null || call.TypeArguments is { Count: > 0 })
            throw new ClrClassUnsupportedException();
        var receiver = EmitMemberReceiver(member.Receiver);
        if (IsClrCollection(receiver))
            return EmitCollectionCall(receiver, member, call);
        var staticType = member.Receiver is BaseExpr ? owner?.BaseTypeName : member.Receiver.CheckedType;
        if (staticType is null)
            throw new ClrClassUnsupportedException();
        var declaration = plan.ResolveMethodDeclaration(staticType, member.Name);
        EmitArguments(call.Arguments, declaration.Parameters);
        LoadContext();
        il.Emit(member.Receiver is BaseExpr || declaration.VirtualKind == VirtualKind.None ? OpCodes.Call : OpCodes.Callvirt,
            plan.Method(call));
        return declaration.ReturnType is null ? typeof(void) : plan.ResolveType(declaration.ReturnType);
    }

    private void EmitArguments(IReadOnlyList<Expr> arguments, IReadOnlyList<Parameter> parameters)
    {
        if (arguments.Count != parameters.Count)
            throw new ClrClassUnsupportedException();
        for (int i = 0; i < arguments.Count; i++)
            ConvertValue(EmitExpression(arguments[i]), plan.ResolveType(parameters[i].TypeName));
    }

    private Type EmitUnary(UnaryExpr unary)
    {
        var operand = EmitExpression(unary.Operand);
        switch (unary.Operator.ToUpperInvariant())
        {
            case "+" when IsNumber(operand):
                return operand!;
            case "-" when operand == typeof(double):
                il.Emit(OpCodes.Neg);
                return operand;
            case "-" when operand == typeof(long):
                var value = il.DeclareLocal(typeof(long));
                il.Emit(OpCodes.Stloc, value);
                il.Emit(OpCodes.Ldc_I8, 0L);
                il.Emit(OpCodes.Ldloc, value);
                MarkFault(unary.Span);
                il.Emit(OpCodes.Sub_Ovf);
                return operand;
            case "NOT" when operand == typeof(bool):
                InvertBoolean();
                return operand;
            default:
                throw new ClrClassUnsupportedException();
        }
    }

    private Type EmitBinary(BinaryExpr binary)
    {
        string operation = binary.Operator.ToUpperInvariant();
        if (operation is "AND" or "OR")
        {
            Require(EmitExpression(binary.Left), typeof(bool));
            var leftFacts = new HashSet<LocalBuilder>(nonNullLocals);
            var shortCircuit = il.DefineLabel();
            var done = il.DefineLabel();
            bool isOr = operation == "OR";
            il.Emit(isOr ? OpCodes.Brtrue : OpCodes.Brfalse, shortCircuit);
            Require(EmitExpression(binary.Right), typeof(bool));
            il.Emit(OpCodes.Br, done);
            il.MarkLabel(shortCircuit);
            il.Emit(isOr ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.MarkLabel(done);
            // A check inside the right operand may never execute. Retain
            // only the facts that hold after evaluating the left operand.
            nonNullLocals.IntersectWith(leftFacts);
            return typeof(bool);
        }
        var left = EmitExpression(binary.Left);
        var right = EmitExpression(binary.Right);
        if (IsNumber(left) && IsNumber(right))
            return EmitNumericBinary(binary, operation, left!, right!);
        if (left == typeof(string) && right == typeof(string))
            return EmitStringBinary(operation);
        if ((left == typeof(bool) && right == typeof(bool) || IsReference(left) && IsReference(right)) &&
            operation is "=" or "<>")
        {
            il.Emit(OpCodes.Ceq);
            if (operation == "<>")
                InvertBoolean();
            return typeof(bool);
        }
        throw new ClrClassUnsupportedException();
    }

    private Type EmitNumericBinary(BinaryExpr binary, string operation, Type left, Type right)
    {
        bool floating = left == typeof(double) || right == typeof(double) || operation == "/";
        if (floating)
        {
            if (right == typeof(long))
                il.Emit(OpCodes.Conv_R8);
            if (left == typeof(long))
            {
                var converted = il.DeclareLocal(typeof(double));
                il.Emit(OpCodes.Stloc, converted);
                il.Emit(OpCodes.Conv_R8);
                il.Emit(OpCodes.Ldloc, converted);
            }
        }
        var result = floating ? typeof(double) : typeof(long);
        switch (operation)
        {
            case "=": il.Emit(OpCodes.Ceq); return typeof(bool);
            case "<>": il.Emit(OpCodes.Ceq); InvertBoolean(); return typeof(bool);
            case "<": il.Emit(OpCodes.Clt); return typeof(bool);
            case ">": il.Emit(OpCodes.Cgt); return typeof(bool);
            case "<=": il.Emit(floating ? OpCodes.Cgt_Un : OpCodes.Cgt); InvertBoolean(); return typeof(bool);
            case ">=": il.Emit(floating ? OpCodes.Clt_Un : OpCodes.Clt); InvertBoolean(); return typeof(bool);
            case "+": case "-": case "*":
                if (!floating)
                    MarkFault(binary.Span);
                il.Emit((operation, floating) switch
                {
                    ("+", false) => OpCodes.Add_Ovf,
                    ("-", false) => OpCodes.Sub_Ovf,
                    ("*", false) => OpCodes.Mul_Ovf,
                    ("+", true) => OpCodes.Add,
                    ("-", true) => OpCodes.Sub,
                    _ => OpCodes.Mul
                });
                return result;
            case "\\" when !floating:
                MarkFault(binary.Span);
                il.Emit(OpCodes.Div);
                return result;
            case "MOD" when !floating:
                // A known nonzero divisor other than -1 cannot fault.
                if (binary.Right is LiteralExpr { Value: long literal } && literal != 0 && literal != -1)
                    il.Emit(OpCodes.Rem);
                else
                {
                    MarkFault(binary.Span);
                    il.Emit(OpCodes.Call, ContextMethod(nameof(ClrClassFaultContext.Remainder)));
                }
                return result;
            case "/":
                MarkFault(binary.Span);
                il.Emit(OpCodes.Call, ContextMethod(nameof(ClrClassFaultContext.Divide)));
                return result;
            default:
                throw new ClrClassUnsupportedException();
        }
    }

    private Type EmitStringBinary(string operation)
    {
        if (operation == "&")
        {
            il.Emit(OpCodes.Call, typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!);
            return typeof(string);
        }
        if (operation is "=" or "<>")
        {
            il.Emit(OpCodes.Call, typeof(string).GetMethod(nameof(string.Equals), [typeof(string), typeof(string)])!);
            if (operation == "<>")
                InvertBoolean();
            return typeof(bool);
        }
        il.Emit(OpCodes.Call, typeof(string).GetMethod(nameof(string.CompareOrdinal), [typeof(string), typeof(string)])!);
        il.Emit(OpCodes.Ldc_I4_0);
        switch (operation)
        {
            case "<": il.Emit(OpCodes.Clt); break;
            case ">": il.Emit(OpCodes.Cgt); break;
            case "<=": il.Emit(OpCodes.Cgt); InvertBoolean(); break;
            case ">=": il.Emit(OpCodes.Clt); InvertBoolean(); break;
            default: throw new ClrClassUnsupportedException();
        }
        return typeof(bool);
    }

    private void InvertBoolean()
    {
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ceq);
    }
}
