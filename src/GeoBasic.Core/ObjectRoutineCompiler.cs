using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        internal sealed class BoundObjectRoutine(BytecodeBody body, RoutineDecl routine, ClassDecl owner, ObjectLayout layout)
        {
            internal BytecodeBody Body { get; } = body;
            private NativeObjectRoutine? native;
            private bool attempted;
            private PreparedNativeBlock? complex;
            private bool attemptedComplex;

            internal bool TryInvokeNative(Execution execution, ObjectInstance instance, ReadOnlySpan<VmValue> arguments, out VmValue result)
            {
                if (!attempted)
                {
                    attempted = true;
                    native = NativeObjectRoutine.TryCompile(Body, routine, owner, layout);
                }
                if (native is not null && native.TryInvoke(instance, arguments, out result))
                    return true;

                if (!attemptedComplex)
                {
                    attemptedComplex = true;
                    // Derived constructor bytecode excludes the initial explicit
                    // base call. Its canonical chain runs before the native tail.
                    IReadOnlyList<Stmt>? bodyOverride = null;
                    if (owner.BaseTypeName is not null && routine.Name.Equals("New", StringComparison.OrdinalIgnoreCase) &&
                        routine.Body.FirstOrDefault() is ExprStmt { Expression: CallExpr
                        { Callee: MemberExpr { Receiver: BaseExpr, Name: var name } } } &&
                        name.Equals("New", StringComparison.OrdinalIgnoreCase))
                        bodyOverride = routine.Body.Skip(1).ToArray();
                    complex = execution.PrepareNativeBlock(NativeBlock.TryCompileRoutine(routine,
                        execution.ResolveNativeLeaf, execution.IsUnshadowedBuiltin, execution.IsNativeObjectType,
                        owner.Name, bodyOverride, resolveLiteralFieldSlot: execution.ResolveLiteralFieldSlot));
                }
                if (complex is not null && execution.TryRunNativeObjectRoutine(complex, routine, owner,
                    instance, arguments, out result))
                    return true;
                result = default;
                return false;
            }
        }

        private readonly Dictionary<ObjectLayout, Dictionary<RoutineDecl, BoundObjectRoutine>> objectRoutineTargets =
            new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ObjectLayout, BoundObjectRoutine?> rootConstructorTargets =
            new(ReferenceEqualityComparer.Instance);

        private void ClearObjectRoutineTargets()
        {
            objectRoutineTargets.Clear();
            rootConstructorTargets.Clear();
        }

        private BoundObjectRoutine? BindRootConstructor(ObjectLayout layout, ClassDecl owner, RoutineDecl constructor)
        {
            if (!rootConstructorTargets.TryGetValue(layout, out var target))
            {
                target = BindObjectRoutine(layout, constructor, owner, BytecodeKeys.Routine(owner, constructor));
                rootConstructorTargets.Add(layout, target);
            }
            return target;
        }

        private BoundObjectRoutine? BindObjectRoutine(ObjectLayout layout, RoutineDecl routine, ClassDecl owner, string key)
        {
            if (!objectRoutineTargets.TryGetValue(layout, out var methods))
            {
                methods = new(ReferenceEqualityComparer.Instance);
                objectRoutineTargets.Add(layout, methods);
            }
            if (methods.TryGetValue(routine, out var existing))
                return existing;
            if (!compiledBodies.TryGetValue(key, out var body))
                return null;
            var target = new BoundObjectRoutine(body, routine, owner, layout);
            methods.Add(routine, target);
            return target;
        }
    }

    /// <summary>Emits verified straight-line method bytecode over scalar fields and locals.</summary>
    internal sealed class NativeObjectRoutine
    {
        private delegate VmValue Entry(ObjectInstance instance, ReadOnlySpan<VmValue> arguments, ref int location);
        private enum Kind { Integer, Boolean, Receiver, IntegerField, BooleanField, IntegerLocal, BooleanLocal, Nothing }
        private sealed class UnsupportedException : Exception;

        private readonly BytecodeBody body;
        private readonly Entry invoke;
        private readonly Kind[] parameters;
        private bool disabled;

        private NativeObjectRoutine(BytecodeBody body, Entry invoke, Kind[] parameters)
        {
            this.body = body;
            this.invoke = invoke;
            this.parameters = parameters;
        }

        internal static NativeObjectRoutine? TryCompile(BytecodeBody body, RoutineDecl routine, ClassDecl owner, ObjectLayout layout)
        {
            if (!RuntimeFeature.IsDynamicCodeSupported || !RuntimeFeature.IsDynamicCodeCompiled ||
                routine.TypeParameters is { Count: > 0 } || body.Instructions.Count > 512)
                return null;
            try
            {
                var parameters = routine.Parameters.Select(parameter => ParseKind(parameter.TypeName)).ToArray();
                var result = routine.ReturnType is null ? Kind.Nothing : ParseKind(routine.ReturnType);
                var method = new DynamicMethod("GeoBasicNativeObjectRoutine", typeof(VmValue),
                    [typeof(ObjectInstance), typeof(ReadOnlySpan<VmValue>), typeof(int).MakeByRefType()],
                    typeof(NativeObjectRoutine).Module, skipVisibility: true);
                var emitter = new Emitter(method.GetILGenerator(), layout, owner);
                emitter.Emit(body, routine, parameters, result);
                return new NativeObjectRoutine(body, method.CreateDelegate<Entry>(), parameters);
            }
            catch (UnsupportedException)
            {
                return null;
            }
            catch (Exception error) when (error is NotSupportedException or InvalidProgramException or MethodAccessException)
            {
                return null;
            }
        }

        internal bool TryInvoke(ObjectInstance instance, ReadOnlySpan<VmValue> arguments, out VmValue result)
        {
            result = default;
            if (disabled || arguments.Length != parameters.Length)
                return false;
            for (int i = 0; i < parameters.Length; i++)
                if (arguments[i].Kind != (parameters[i] == Kind.Integer ? VmValueKind.Integer : VmValueKind.Boolean))
                    return false;

            int location = -1;
            try
            {
                result = invoke(instance, arguments, ref location);
                return true;
            }
            catch (Exception error) when (location < 0 && error is (NotSupportedException or InvalidProgramException or MethodAccessException))
            {
                // A JIT failure before entry cannot have changed any fields.
                disabled = true;
                return false;
            }
            catch (OverflowException) when (location >= 0)
            {
                throw new BasicException(body.Instructions[location].Span, "Integer overflow.");
            }
            catch (DivideByZeroException) when (location >= 0)
            {
                throw new BasicException(body.Instructions[location].Span, "Division by zero.");
            }
        }

        private static Kind ParseKind(string? typeName) => typeName?.ToUpperInvariant() switch
        {
            "INTEGER" => Kind.Integer,
            "BOOLEAN" => Kind.Boolean,
            _ => throw new UnsupportedException()
        };

        private static long ReadInteger(ObjectInstance instance, int slot) => instance.ReadPrimitiveFieldBits(slot);
        private static bool ReadBoolean(ObjectInstance instance, int slot) => instance.ReadPrimitiveFieldBits(slot) != 0;
        private static void WriteInteger(ObjectInstance instance, int slot, long value) => instance.WritePrimitiveFieldBits(slot, value);
        private static void WriteBoolean(ObjectInstance instance, int slot, bool value) => instance.WritePrimitiveFieldBits(slot, value ? 1 : 0);
        private static long Remainder(long value, long divisor) => divisor == -1 ? 0L : value % divisor;

        private sealed class Emitter(ILGenerator il, ObjectLayout layout, ClassDecl owner)
        {
            private readonly record struct Variable(Kind Kind, LocalBuilder Local);
            private readonly Stack<Kind> stack = new();
            private readonly Dictionary<string, Variable> variables = new(StringComparer.OrdinalIgnoreCase);

            private static readonly MethodInfo SpanItem = typeof(ReadOnlySpan<VmValue>).GetProperty("Item")!.GetMethod!;
            private static readonly MethodInfo IntegerValue = typeof(VmValue).GetProperty(nameof(VmValue.IntegerValue))!.GetMethod!;
            private static readonly MethodInfo BooleanValue = typeof(VmValue).GetProperty(nameof(VmValue.BooleanValue))!.GetMethod!;
            private static readonly MethodInfo FromInteger = typeof(VmValue).GetMethod(nameof(VmValue.FromInteger))!;
            private static readonly MethodInfo FromBoolean = typeof(VmValue).GetMethod(nameof(VmValue.FromBoolean))!;
            private static MethodInfo Helper(string name) => typeof(NativeObjectRoutine).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
            private static readonly MethodInfo ReadIntegerMethod = Helper(nameof(ReadInteger));
            private static readonly MethodInfo ReadBooleanMethod = Helper(nameof(ReadBoolean));
            private static readonly MethodInfo WriteIntegerMethod = Helper(nameof(WriteInteger));
            private static readonly MethodInfo WriteBooleanMethod = Helper(nameof(WriteBoolean));
            private static readonly MethodInfo RemainderMethod = Helper(nameof(Remainder));

            internal void Emit(BytecodeBody body, RoutineDecl routine, Kind[] parameters, Kind returnKind)
            {
                Location(0);
                for (int i = 0; i < parameters.Length; i++)
                {
                    var variable = Declare(routine.Parameters[i].Name, parameters[i]);
                    il.Emit(OpCodes.Ldarga_S, (byte)1);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Call, SpanItem);
                    il.Emit(OpCodes.Call, parameters[i] == Kind.Integer ? IntegerValue : BooleanValue);
                    il.Emit(OpCodes.Stloc, variable.Local);
                }
                for (int index = 0; index < body.Instructions.Count; index++)
                {
                    var instruction = body.Instructions[index];
                    switch (instruction.Code)
                    {
                        case OpCode.LoadReceiver when instruction.Text!.Equals("Me", StringComparison.OrdinalIgnoreCase):
                        case OpCode.LoadBase:
                            il.Emit(OpCodes.Ldarg_0);
                            stack.Push(Kind.Receiver);
                            break;
                        case OpCode.LoadName:
                            if (!variables.TryGetValue(instruction.Text!, out var variable))
                                throw new UnsupportedException();
                            il.Emit(OpCodes.Ldloc, variable.Local);
                            stack.Push(variable.Kind);
                            break;
                        case OpCode.AddressName:
                            if (!variables.TryGetValue(instruction.Text!, out var address))
                                throw new UnsupportedException();
                            il.Emit(OpCodes.Ldloca, address.Local);
                            stack.Push(address.Kind == Kind.Integer ? Kind.IntegerLocal : Kind.BooleanLocal);
                            break;
                        case OpCode.ReadMember:
                        case OpCode.AddressMember:
                            EmitMember(instruction);
                            break;
                        case OpCode.PushInteger:
                            il.Emit(OpCodes.Ldc_I8, instruction.Integer);
                            stack.Push(Kind.Integer);
                            break;
                        case OpCode.PushBoolean:
                            il.Emit(instruction.Flag ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                            stack.Push(Kind.Boolean);
                            break;
                        case OpCode.LoadDefault:
                            var kind = ParseKind(instruction.Text);
                            if (kind == Kind.Integer)
                                il.Emit(OpCodes.Ldc_I8, 0L);
                            else
                                il.Emit(OpCodes.Ldc_I4_0);
                            stack.Push(kind);
                            break;
                        case OpCode.Declare:
                            var declaration = Declare(instruction.Text!, ParseKind(instruction.TypeName));
                            Require(stack.Pop(), declaration.Kind);
                            il.Emit(OpCodes.Stloc, declaration.Local);
                            break;
                        case OpCode.Store:
                            EmitStore();
                            break;
                        case OpCode.Binary:
                            EmitBinary(instruction.Text!, index);
                            break;
                        case OpCode.Unary:
                            EmitUnary(instruction.Text!, index);
                            break;
                        case OpCode.PushNothing:
                            var nothing = il.DeclareLocal(typeof(VmValue));
                            il.Emit(OpCodes.Ldloca, nothing);
                            il.Emit(OpCodes.Initobj, typeof(VmValue));
                            il.Emit(OpCodes.Ldloc, nothing);
                            stack.Push(Kind.Nothing);
                            break;
                        case OpCode.Return:
                            Require(stack.Pop(), returnKind);
                            if (stack.Count != 0)
                                throw new UnsupportedException();
                            if (returnKind == Kind.Integer)
                                il.Emit(OpCodes.Call, FromInteger);
                            else if (returnKind == Kind.Boolean)
                                il.Emit(OpCodes.Call, FromBoolean);
                            il.Emit(OpCodes.Ret);
                            return;
                        default:
                            throw new UnsupportedException();
                    }
                }
                throw new UnsupportedException();
            }

            private Variable Declare(string name, Kind kind)
            {
                var variable = new Variable(kind, il.DeclareLocal(kind == Kind.Integer ? typeof(long) : typeof(bool)));
                if (!variables.TryAdd(name, variable))
                    throw new UnsupportedException();
                return variable;
            }

            private void EmitMember(Instruction instruction)
            {
                Require(stack.Pop(), Kind.Receiver);
                var bound = layout.FindMember(instruction.Text!, instruction.Flag ? owner.BaseTypeName : null);
                if (bound.StorageSlot < 0)
                    throw new UnsupportedException();
                var kind = ParseKind(bound.Declaration switch
                {
                    FieldDecl field => field.TypeName,
                    PropertyDecl property => property.TypeName,
                    _ => null
                });
                il.Emit(OpCodes.Ldc_I4, bound.StorageSlot);
                if (instruction.Code == OpCode.AddressMember)
                    stack.Push(kind == Kind.Integer ? Kind.IntegerField : Kind.BooleanField);
                else
                {
                    il.Emit(OpCodes.Call, kind == Kind.Integer ? ReadIntegerMethod : ReadBooleanMethod);
                    stack.Push(kind);
                }
            }

            private void EmitStore()
            {
                var value = stack.Pop();
                switch (stack.Pop())
                {
                    case Kind.IntegerField:
                        Require(value, Kind.Integer);
                        il.Emit(OpCodes.Call, WriteIntegerMethod);
                        break;
                    case Kind.BooleanField:
                        Require(value, Kind.Boolean);
                        il.Emit(OpCodes.Call, WriteBooleanMethod);
                        break;
                    case Kind.IntegerLocal:
                        Require(value, Kind.Integer);
                        il.Emit(OpCodes.Stind_I8);
                        break;
                    case Kind.BooleanLocal:
                        Require(value, Kind.Boolean);
                        il.Emit(OpCodes.Stind_I1);
                        break;
                    default:
                        throw new UnsupportedException();
                }
            }

            private void EmitUnary(string operation, int index)
            {
                var kind = stack.Peek();
                switch (operation)
                {
                    case "+": Require(kind, Kind.Integer); break;
                    case "-":
                        Require(kind, Kind.Integer);
                        Location(index);
                        var operand = il.DeclareLocal(typeof(long));
                        il.Emit(OpCodes.Stloc, operand);
                        il.Emit(OpCodes.Ldc_I8, 0L);
                        il.Emit(OpCodes.Ldloc, operand);
                        il.Emit(OpCodes.Sub_Ovf);
                        break;
                    case "NOT":
                        Require(kind, Kind.Boolean);
                        InvertBoolean();
                        break;
                    default: throw new UnsupportedException();
                }
            }

            private void EmitBinary(string operation, int index)
            {
                var right = stack.Pop();
                var left = stack.Pop();
                Require(right, left);
                if (operation is "=" or "<>")
                {
                    if (left is not (Kind.Integer or Kind.Boolean))
                        throw new UnsupportedException();
                    il.Emit(OpCodes.Ceq);
                    if (operation == "<>")
                        InvertBoolean();
                    stack.Push(Kind.Boolean);
                    return;
                }
                Require(left, Kind.Integer);
                if (operation is "<" or ">" or "<=" or ">=")
                {
                    il.Emit(operation is "<" or ">=" ? OpCodes.Clt : OpCodes.Cgt);
                    if (operation is "<=" or ">=")
                        InvertBoolean();
                    stack.Push(Kind.Boolean);
                    return;
                }
                Location(index);
                if (operation == "MOD")
                    il.Emit(OpCodes.Call, RemainderMethod);
                else
                    il.Emit(operation switch
                    {
                        "+" => OpCodes.Add_Ovf,
                        "-" => OpCodes.Sub_Ovf,
                        "*" => OpCodes.Mul_Ovf,
                        "\\" => OpCodes.Div,
                        _ => throw new UnsupportedException()
                    });
                stack.Push(Kind.Integer);
            }

            private void InvertBoolean()
            {
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ceq);
            }

            private void Location(int index)
            {
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldc_I4, index);
                il.Emit(OpCodes.Stind_I4);
            }

            private static void Require(Kind actual, Kind expected)
            {
                if (actual != expected)
                    throw new UnsupportedException();
            }
        }
    }
}
