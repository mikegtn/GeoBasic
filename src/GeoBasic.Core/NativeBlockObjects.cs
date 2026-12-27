using System.Reflection.Emit;

namespace GeoBasic.Core;

internal sealed partial class NativeBlock
{
    private sealed partial class Emitter
    {
        private int objectSites;

        private bool IsCheckedObject(Expr expression) => expression.CheckedType is { } type &&
            isObjectType?.Invoke(type) == true;

        // The receiver is checked and the member is resolved before arguments
        // or an assignment's right hand side can alter the source object.
        private int PrepareObjectMember(MemberExpr member)
        {
            // Literal field access is handled separately. Dynamic dispatch can run user code.
            if (checkCancellation || !IsCheckedObject(member.Receiver))
                throw new UnsupportedBlockException();

            int site = objectSites++;
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_0);
            Require(Expression(member.Receiver), ValueType.Object);
            il.Emit(OpCodes.Ldc_I4, Location(member.Receiver.Span));
            il.Emit(OpCodes.Call, ContextMethod("RequireObject"));
            il.Emit(OpCodes.Ldstr, member.Name);
            il.Emit(member.Receiver is BaseExpr ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldc_I4, site);
            il.Emit(OpCodes.Ldc_I4, Location(member.Span));
            il.Emit(OpCodes.Call, ContextMethod("PrepareObjectMember"));
            return site;
        }

        private ValueType ObjectMemberRead(MemberExpr member)
        {
            var result = ParseType(member.CheckedType);
            if (LiteralFieldSlot(member) is int slot)
            {
                il.Emit(OpCodes.Ldarg_0);
                Require(Expression(member.Receiver), ValueType.Object);
                il.Emit(OpCodes.Ldc_I4, slot);
                il.Emit(OpCodes.Ldc_I4, Location(member.Receiver.Span));
                il.Emit(OpCodes.Call, ContextMethod(result switch
                {
                    ValueType.Integer => "ReadLiteralIntegerField",
                    ValueType.Boolean => "ReadLiteralBooleanField",
                    ValueType.Double => "ReadLiteralDoubleField",
                    _ => "ReadLiteralField"
                }));
                if (result is not (ValueType.Integer or ValueType.Boolean or ValueType.Double))
                    ReadValue(result);
                return result;
            }
            il.Emit(OpCodes.Ldarg_0);
            PrepareObjectMember(member);
            il.Emit(OpCodes.Ldc_I4, Location(member.Span));
            il.Emit(OpCodes.Call, ContextMethod("ReadObjectMember"));
            ReadValue(result);
            return result;
        }

        private void ObjectMemberWrite(MemberExpr member, Expr value)
        {
            var type = ParseType(member.CheckedType);
            if (LiteralFieldSlot(member) is int slot)
            {
                // Capture the checked receiver before the assigned expression
                // can replace a property, array element or local reference.
                il.Emit(OpCodes.Ldarg_0);
                Require(Expression(member.Receiver), ValueType.Object);
                il.Emit(OpCodes.Ldc_I4, Location(member.Receiver.Span));
                il.Emit(OpCodes.Call, ContextMethod("RequireObject"));
                il.Emit(OpCodes.Ldc_I4, slot);
                Convert(Expression(value), type);
                if (type is not (ValueType.Integer or ValueType.Boolean or ValueType.Double))
                    EmitValue(type);
                il.Emit(OpCodes.Call, ContextMethod(type switch
                {
                    ValueType.Integer => "WriteLiteralIntegerField",
                    ValueType.Boolean => "WriteLiteralBooleanField",
                    ValueType.Double => "WriteLiteralDoubleField",
                    _ => "WriteLiteralField"
                }));
                return;
            }
            il.Emit(OpCodes.Ldarg_0);
            PrepareObjectMember(member);
            Convert(Expression(value), type);
            EmitValue(type);
            il.Emit(OpCodes.Ldc_I4, Location(member.Span));
            il.Emit(OpCodes.Call, ContextMethod("WriteObjectMember"));
        }

        private int? LiteralFieldSlot(MemberExpr member) =>
            IsCheckedObject(member.Receiver) && member.Receiver.CheckedType is { } receiverType
                ? resolveLiteralFieldSlot?.Invoke(receiverType, member.Name, member.Receiver is BaseExpr, ownerType)
                : null;

        private ValueType ObjectCall(CallExpr call, MemberExpr member)
        {
            if (call.TypeArguments is { Count: > 0 } || member.Name.Equals("New", StringComparison.OrdinalIgnoreCase))
                throw new UnsupportedBlockException();
            var result = call.CheckedType == "Void" ? ValueType.Nothing : ParseType(call.CheckedType);
            il.Emit(OpCodes.Ldarg_0);
            int site = PrepareObjectMember(member);
            if (IsSingleIntegerArgument(call.Arguments))
            {
                Require(Expression(call.Arguments[0]), ValueType.Integer);
                il.Emit(OpCodes.Ldc_I4, Location(call.Span));
                il.Emit(OpCodes.Call, ContextMethod("CallObjectMethodInteger"));
            }
            else
            {
                EmitObjectArguments(call.Arguments, site);
                il.Emit(OpCodes.Ldc_I4, Location(call.Span));
                il.Emit(OpCodes.Call, ContextMethod("CallObjectMethod"));
            }
            if (result == ValueType.Nothing)
                il.Emit(OpCodes.Pop);
            else
                ReadValue(result);
            return result;
        }

        private ValueType NewObject(NewExpr creation)
        {
            if (checkCancellation)
                throw new UnsupportedBlockException();
            int site = objectSites++;
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, creation.TypeName);
            if (IsSingleIntegerArgument(creation.Arguments))
            {
                Require(Expression(creation.Arguments[0]), ValueType.Integer);
                il.Emit(OpCodes.Ldc_I4, Location(creation.Span));
                il.Emit(OpCodes.Call, ContextMethod("NewObjectInteger"));
            }
            else
            {
                EmitObjectArguments(creation.Arguments, site);
                il.Emit(OpCodes.Ldc_I4, Location(creation.Span));
                il.Emit(OpCodes.Call, ContextMethod("NewObject"));
            }
            return ValueType.Object;
        }

        private ValueType ObjectCast(CastExpr cast)
        {
            Require(ParseType(cast.TypeName), ValueType.Object);
            il.Emit(OpCodes.Ldarg_0);
            var source = Expression(cast.Value);
            if (source is not (ValueType.Object or ValueType.Nothing))
                throw new UnsupportedBlockException();
            il.Emit(OpCodes.Ldstr, cast.TypeName);
            il.Emit(cast.IsTry ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldc_I4, Location(cast.Span));
            il.Emit(OpCodes.Call, ContextMethod("CastObject"));
            return ValueType.Object;
        }

        private static bool IsSingleIntegerArgument(IReadOnlyList<Expr> arguments) =>
            arguments.Count == 1 && string.Equals(arguments[0].CheckedType, "Integer", StringComparison.OrdinalIgnoreCase);

        private void EmitObjectArguments(IReadOnlyList<Expr> arguments, int site)
        {
            // Each site has independent storage. A nested call therefore cannot
            // overwrite arguments that an outer call has already evaluated.
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, site);
            il.Emit(OpCodes.Ldc_I4, arguments.Count);
            il.Emit(OpCodes.Call, ContextMethod("ObjectArgumentSpace"));
            for (int i = 0; i < arguments.Count; i++)
            {
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldc_I4, i);
                EmitValue(Expression(arguments[i]));
                il.Emit(OpCodes.Stelem, typeof(VmValue));
            }
        }

        private void ForEachObject(ForEachStmt loop)
        {
            if (checkCancellation)
                throw new UnsupportedBlockException();
            il.Emit(OpCodes.Ldarg_0);
            Require(Expression(loop.Collection), ValueType.ObjectArray);
            il.Emit(OpCodes.Ldc_I4, Location(loop.Span));
            il.Emit(OpCodes.Call, ContextMethod("SnapshotObjectArray"));
            var snapshot = il.DeclareLocal(typeof(Interpreter.ObjectInstance[]));
            il.Emit(OpCodes.Stloc, snapshot);
            var index = il.DeclareLocal(typeof(int));
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, index);

            EnterScope();
            var variable = Declare(loop.Variable, ParseType(loop.InferredType ?? loop.TypeName));
            Require(variable.Type, ValueType.Object);
            var test = il.DefineLabel();
            var next = il.DefineLabel();
            var done = il.DefineLabel();
            il.MarkLabel(test);
            il.Emit(OpCodes.Ldloc, index);
            il.Emit(OpCodes.Ldloc, snapshot);
            il.Emit(OpCodes.Ldlen);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Bge, done);
            il.Emit(OpCodes.Ldloc, snapshot);
            il.Emit(OpCodes.Ldloc, index);
            il.Emit(OpCodes.Ldelem_Ref);
            Store(variable);
            LoopBody("For", loop.Body, next, done);
            il.MarkLabel(next);
            il.Emit(OpCodes.Ldloc, index);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, index);
            il.Emit(OpCodes.Br, test);
            il.MarkLabel(done);
            ExitScope();
        }
    }
}

internal sealed partial class NativeBlockContext
{
    public Interpreter.ObjectInstance?[] SnapshotObjectArray(BasicArray? array, int span)
    {
        if (array is null)
            throw new BasicException(GetLocation(span), "Cannot iterate Nothing.");
        // Capture references before the first iteration. Replacing an array
        // element cannot change which original object will be visited.
        var references = new Interpreter.ObjectInstance?[(int)array.Length];
        for (int i = 0; i < references.Length; i++)
            references[i] = array.ReadObjectAt(i);
        return references;
    }
}
