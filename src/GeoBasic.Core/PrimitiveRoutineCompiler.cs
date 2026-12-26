using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

/// <summary>
/// Native CLR implementation of a standalone, side-effect-free primitive routine.
/// The caller must use this only after type checking and bytecode verification,
/// outside debugging, cancellable execution and pending asynchronous work.
/// </summary>
internal sealed class PrimitiveRoutine
{
    private enum PrimitiveType { Integer, Boolean }
    private delegate VmValue SpanInvoker(ReadOnlySpan<VmValue> arguments);

    private readonly Delegate invoke;
    private readonly PrimitiveType[] parameters;
    private bool disabled;

    internal Delegate? DirectInvoker => disabled ? null : invoke;
    internal void Disable() => disabled = true;

    private PrimitiveRoutine(Delegate invoke, PrimitiveType[] parameters)
    {
        this.invoke = invoke;
        this.parameters = parameters;
    }

    internal static PrimitiveRoutine? TryCompile(RoutineDecl routine)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported || !RuntimeFeature.IsDynamicCodeCompiled ||
            routine.VirtualKind != VirtualKind.None || routine.TypeParameters is { Count: > 0 })
            return null;

        try
        {
            var result = ParseType(routine.ReturnType);
            var parameters = routine.Parameters.Select(parameter => ParseType(parameter.TypeName)).ToArray();
            var delegateType = DirectDelegateType(parameters, result);
            Type[] argumentTypes = delegateType is null
                ? [typeof(ReadOnlySpan<VmValue>)]
                : parameters.Select(ClrType).ToArray();
            var method = new DynamicMethod("GeoBasicPrimitiveRoutine", delegateType is null ? typeof(VmValue) : ClrType(result),
                argumentTypes, typeof(PrimitiveRoutine).Module, skipVisibility: true);
            var emitter = new Emitter(method.GetILGenerator(), result, delegateType is null);
            if (!emitter.EmitRoutine(routine, parameters))
                return null;
            return new PrimitiveRoutine(method.CreateDelegate(delegateType ?? typeof(SpanInvoker)), parameters);
        }
        catch (UnsupportedRoutineException)
        {
            return null;
        }
        catch (Exception error) when (error is NotSupportedException or InvalidProgramException or MethodAccessException)
        {
            // Keep the VM available when this host cannot emit or load dynamic code.
            return null;
        }
    }

    internal bool TryInvoke(ReadOnlySpan<VmValue> args, out VmValue result)
    {
        result = default;
        if (disabled || args.Length != parameters.Length)
            return false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Kind != (parameters[i] == PrimitiveType.Integer ? VmValueKind.Integer : VmValueKind.Boolean))
                return false;
        }

        try
        {
            result = invoke switch
            {
                Func<long> f => VmValue.FromInteger(f()),
                Func<bool> f => VmValue.FromBoolean(f()),
                Func<long, long> f => VmValue.FromInteger(f(args[0].IntegerValue)),
                Func<long, bool> f => VmValue.FromBoolean(f(args[0].IntegerValue)),
                Func<bool, long> f => VmValue.FromInteger(f(args[0].BooleanValue)),
                Func<bool, bool> f => VmValue.FromBoolean(f(args[0].BooleanValue)),
                Func<long, long, long> f => VmValue.FromInteger(f(args[0].IntegerValue, args[1].IntegerValue)),
                Func<long, long, bool> f => VmValue.FromBoolean(f(args[0].IntegerValue, args[1].IntegerValue)),
                Func<long, long, long, long> f => VmValue.FromInteger(f(args[0].IntegerValue, args[1].IntegerValue, args[2].IntegerValue)),
                Func<long, long, long, bool> f => VmValue.FromBoolean(f(args[0].IntegerValue, args[1].IntegerValue, args[2].IntegerValue)),
                SpanInvoker f => f(args),
                _ => throw new InvalidOperationException("Invalid primitive routine delegate.")
            };
            return true;
        }
        catch (Exception error) when (error is OverflowException or DivideByZeroException)
        {
            // These routines have no side effects. The canonical VM can execute
            // again to produce the exact GeoBasic error message and source span.
            return false;
        }
        catch (Exception error) when (error is InvalidProgramException or NotSupportedException or MethodAccessException)
        {
            // Dynamic code is optional. A host-specific JIT failure is permanent for
            // this delegate, and the side-effect-free routine can safely use the VM.
            disabled = true;
            return false;
        }
    }

    private static Type? DirectDelegateType(PrimitiveType[] parameters, PrimitiveType result)
    {
        bool integer = result == PrimitiveType.Integer;
        if (parameters.Length == 0)
            return integer ? typeof(Func<long>) : typeof(Func<bool>);
        if (parameters.Length == 1)
        {
            if (parameters[0] == PrimitiveType.Integer)
                return integer ? typeof(Func<long, long>) : typeof(Func<long, bool>);
            return integer ? typeof(Func<bool, long>) : typeof(Func<bool, bool>);
        }
        if (parameters.All(type => type == PrimitiveType.Integer))
        {
            if (parameters.Length == 2)
                return integer ? typeof(Func<long, long, long>) : typeof(Func<long, long, bool>);
            if (parameters.Length == 3)
                return integer ? typeof(Func<long, long, long, long>) : typeof(Func<long, long, long, bool>);
        }
        return null;
    }

    private static PrimitiveType ParseType(string? typeName)
    {
        if (string.Equals(typeName, "Integer", StringComparison.OrdinalIgnoreCase))
            return PrimitiveType.Integer;
        if (string.Equals(typeName, "Boolean", StringComparison.OrdinalIgnoreCase))
            return PrimitiveType.Boolean;
        throw new UnsupportedRoutineException();
    }

    private static Type ClrType(PrimitiveType type) => type == PrimitiveType.Integer ? typeof(long) : typeof(bool);

    private sealed class UnsupportedRoutineException : Exception;

    private sealed class Emitter(ILGenerator il, PrimitiveType returnType, bool spanArguments)
    {
        private readonly record struct Local(PrimitiveType Type, LocalBuilder Storage);
        private readonly Stack<Dictionary<string, Local>> scopes = new();

        private static readonly MethodInfo SpanItem = typeof(ReadOnlySpan<VmValue>).GetProperty("Item")!.GetMethod!;
        private static readonly MethodInfo IntegerValue = typeof(VmValue).GetProperty(nameof(VmValue.IntegerValue))!.GetMethod!;
        private static readonly MethodInfo BooleanValue = typeof(VmValue).GetProperty(nameof(VmValue.BooleanValue))!.GetMethod!;
        private static readonly MethodInfo FromInteger = typeof(VmValue).GetMethod(nameof(VmValue.FromInteger), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        private static readonly MethodInfo FromBoolean = typeof(VmValue).GetMethod(nameof(VmValue.FromBoolean), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        private static readonly ConstructorInfo DivideByZero = typeof(DivideByZeroException).GetConstructor(Type.EmptyTypes)!;

        public bool EmitRoutine(RoutineDecl routine, PrimitiveType[] parameters)
        {
            EnterScope();
            for (int i = 0; i < parameters.Length; i++)
            {
                var local = Declare(routine.Parameters[i].Name, parameters[i]);
                if (spanArguments)
                {
                    il.Emit(OpCodes.Ldarga_S, (byte)0);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Call, SpanItem);
                    il.Emit(OpCodes.Call, parameters[i] == PrimitiveType.Integer ? IntegerValue : BooleanValue);
                }
                else
                {
                    il.Emit(OpCodes.Ldarg, (short)i);
                }
                il.Emit(OpCodes.Stloc, local.Storage);
            }
            bool returns = Statements(routine.Body);
            ExitScope();
            // Place a valid unreachable terminator after bodies whose final
            // emitted control-flow label has no following instruction.
            if (returns)
            {
                EmitDefault(returnType);
                EmitReturn();
            }
            return returns;
        }

        private void EnterScope() => scopes.Push(new Dictionary<string, Local>(StringComparer.OrdinalIgnoreCase));
        private void ExitScope() => scopes.Pop();

        private Local Declare(string name, PrimitiveType type)
        {
            var local = new Local(type, il.DeclareLocal(ClrType(type)));
            if (!scopes.Peek().TryAdd(name, local))
                throw new UnsupportedRoutineException();
            return local;
        }

        private Local Find(string name)
        {
            foreach (var scope in scopes)
                if (scope.TryGetValue(name, out var local))
                    return local;
            throw new UnsupportedRoutineException();
        }

        private static void Require(PrimitiveType actual, PrimitiveType expected)
        {
            if (actual != expected)
                throw new UnsupportedRoutineException();
        }

        private bool Statements(IReadOnlyList<Stmt> statements)
        {
            bool returns = false;
            foreach (var statement in statements)
                returns |= Statement(statement);
            return returns;
        }

        private bool ScopedStatements(IReadOnlyList<Stmt> statements)
        {
            EnterScope();
            bool returns = Statements(statements);
            ExitScope();
            return returns;
        }

        private bool Statement(Stmt statement)
        {
            switch (statement)
            {
                case DimStmt declaration:
                {
                    PrimitiveType type;
                    if (declaration.Initializer is { } initializer)
                    {
                        type = Expression(initializer);
                        if (declaration.TypeName is not null)
                            Require(type, ParseType(declaration.TypeName));
                    }
                    else
                    {
                        type = ParseType(declaration.TypeName);
                        EmitDefault(type);
                    }
                    il.Emit(OpCodes.Stloc, Declare(declaration.Name, type).Storage);
                    return false;
                }
                case AssignStmt { Target: NameExpr name } assignment:
                {
                    var local = Find(name.Name);
                    Require(Expression(assignment.Value), local.Type);
                    il.Emit(OpCodes.Stloc, local.Storage);
                    return false;
                }
                case ReturnStmt { Value: not null } returned:
                    Require(Expression(returned.Value), returnType);
                    EmitReturn();
                    return true;
                case IfStmt conditional:
                    return Conditional(conditional);
                case WhileStmt loop:
                    While(loop);
                    return false;
                case ForStmt loop:
                    For(loop);
                    return false;
                case ExitStmt exit:
                    il.Emit(OpCodes.Br, NamedLoop(exit.Loop).Exit);
                    return true;
                case ContinueStmt next:
                    il.Emit(OpCodes.Br, NamedLoop(next.Loop).Next);
                    return true;
                default:
                    throw new UnsupportedRoutineException();
            }
        }

        private void EmitDefault(PrimitiveType type)
        {
            if (type == PrimitiveType.Integer)
                il.Emit(OpCodes.Ldc_I8, 0L);
            else
                il.Emit(OpCodes.Ldc_I4_0);
        }

        private void EmitReturn()
        {
            if (spanArguments)
                il.Emit(OpCodes.Call, returnType == PrimitiveType.Integer ? FromInteger : FromBoolean);
            il.Emit(OpCodes.Ret);
        }

        private bool Conditional(IfStmt conditional)
        {
            Require(Expression(conditional.Condition), PrimitiveType.Boolean);
            var otherwise = il.DefineLabel();
            var done = il.DefineLabel();
            il.Emit(OpCodes.Brfalse, otherwise);
            bool thenReturns = ScopedStatements(conditional.Then);
            il.Emit(OpCodes.Br, done);
            il.MarkLabel(otherwise);
            bool elseReturns = ScopedStatements(conditional.Else);
            il.MarkLabel(done);
            return thenReturns && elseReturns;
        }

        // Next starts the following pass of the loop and Exit is the first instruction after it.
        private readonly Stack<(string Kind, Label Next, Label Exit)> loops = new();

        private (string Kind, Label Next, Label Exit) NamedLoop(string kind) => loops.First(loop => loop.Kind == kind);

        private void LoopBody(string kind, IReadOnlyList<Stmt> body, Label next, Label exit)
        {
            loops.Push((kind, next, exit));
            ScopedStatements(body);
            loops.Pop();
        }

        private void While(WhileStmt loop)
        {
            var test = il.DefineLabel();
            var done = il.DefineLabel();
            il.MarkLabel(test);
            Require(Expression(loop.Condition), PrimitiveType.Boolean);
            il.Emit(OpCodes.Brfalse, done);
            LoopBody("While", loop.Body, test, done);
            il.Emit(OpCodes.Br, test);
            il.MarkLabel(done);
        }

        private LocalBuilder IntegerTemporary(Expr expression)
        {
            Require(Expression(expression), PrimitiveType.Integer);
            var storage = il.DeclareLocal(typeof(long));
            il.Emit(OpCodes.Stloc, storage);
            return storage;
        }

        private void For(ForStmt loop)
        {
            // The bounds and step are evaluated once, in the surrounding scope,
            // before a new loop variable is declared or an existing one assigned.
            var start = IntegerTemporary(loop.Start);
            var end = IntegerTemporary(loop.End);
            LocalBuilder step;
            if (loop.Step is null)
            {
                step = il.DeclareLocal(typeof(long));
                il.Emit(OpCodes.Ldc_I8, 1L);
                il.Emit(OpCodes.Stloc, step);
            }
            else
            {
                step = IntegerTemporary(loop.Step);
            }

            long? constantStep = loop.Step switch { null => 1L, LiteralExpr { Value: long value } => value, _ => null };
            if (constantStep is null || constantStep == 0)
            {
                var nonzero = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, step);
                il.Emit(OpCodes.Brtrue, nonzero);
                // Trigger the same deoptimisation as an arithmetic error so the VM
                // can report its dedicated For Step cannot be zero diagnostic.
                il.Emit(OpCodes.Newobj, DivideByZero);
                il.Emit(OpCodes.Throw);
                il.MarkLabel(nonzero);
            }

            EnterScope();
            var variable = loop.TypeName is not null
                ? Declare(loop.Variable, ParseType(loop.TypeName))
                : Find(loop.Variable);
            Require(variable.Type, PrimitiveType.Integer);
            il.Emit(OpCodes.Ldloc, start);
            il.Emit(OpCodes.Stloc, variable.Storage);

            var test = il.DefineLabel();
            var next = il.DefineLabel();
            var done = il.DefineLabel();
            if (constantStep is long constant && constant != 0)
            {
                il.MarkLabel(test);
                il.Emit(OpCodes.Ldloc, variable.Storage);
                il.Emit(OpCodes.Ldloc, end);
                il.Emit(constant > 0 ? OpCodes.Bgt : OpCodes.Blt, done);
                LoopBody("For", loop.Body, next, done);
                il.MarkLabel(next);

                // The body can modify the control variable. Test its actual
                // value against the last representable increment before advancing.
                il.Emit(OpCodes.Ldloc, variable.Storage);
                il.Emit(OpCodes.Ldc_I8, constant > 0 ? long.MaxValue - constant : long.MinValue - constant);
                il.Emit(constant > 0 ? OpCodes.Bgt : OpCodes.Blt, done);
                il.Emit(OpCodes.Ldloc, variable.Storage);
                il.Emit(OpCodes.Ldc_I8, constant);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, variable.Storage);
                il.Emit(OpCodes.Br, test);
                il.MarkLabel(done);
                ExitScope();
                return;
            }

            var descendingTest = il.DefineLabel();
            var body = il.DefineLabel();
            var descendingAdvance = il.DefineLabel();
            var advance = il.DefineLabel();

            il.MarkLabel(test);
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Ldc_I8, 0L);
            il.Emit(OpCodes.Blt, descendingTest);
            il.Emit(OpCodes.Ldloc, variable.Storage);
            il.Emit(OpCodes.Ldloc, end);
            il.Emit(OpCodes.Bgt, done);
            il.Emit(OpCodes.Br, body);
            il.MarkLabel(descendingTest);
            il.Emit(OpCodes.Ldloc, variable.Storage);
            il.Emit(OpCodes.Ldloc, end);
            il.Emit(OpCodes.Blt, done);
            il.MarkLabel(body);
            LoopBody("For", loop.Body, next, done);
            il.MarkLabel(next);

            // Increment overflow terminates a For loop, leaving its last
            // representable counter unchanged. Check it before updating.
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Ldc_I8, 0L);
            il.Emit(OpCodes.Blt, descendingAdvance);
            il.Emit(OpCodes.Ldloc, variable.Storage);
            il.Emit(OpCodes.Ldc_I8, long.MaxValue);
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Bgt, done);
            il.Emit(OpCodes.Br, advance);
            il.MarkLabel(descendingAdvance);
            il.Emit(OpCodes.Ldloc, variable.Storage);
            il.Emit(OpCodes.Ldc_I8, long.MinValue);
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Blt, done);
            il.MarkLabel(advance);
            il.Emit(OpCodes.Ldloc, variable.Storage);
            il.Emit(OpCodes.Ldloc, step);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, variable.Storage);
            il.Emit(OpCodes.Br, test);
            il.MarkLabel(done);
            ExitScope();
        }

        private PrimitiveType Expression(Expr expression)
        {
            switch (expression)
            {
                case LiteralExpr { Value: long number }:
                    il.Emit(OpCodes.Ldc_I8, number);
                    return PrimitiveType.Integer;
                case LiteralExpr { Value: bool boolean }:
                    il.Emit(boolean ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                    return PrimitiveType.Boolean;
                case NameExpr name:
                    var local = Find(name.Name);
                    il.Emit(OpCodes.Ldloc, local.Storage);
                    return local.Type;
                case UnaryExpr unary:
                    return Unary(unary);
                case BinaryExpr binary:
                    return Binary(binary);
                default:
                    throw new UnsupportedRoutineException();
            }
        }

        private PrimitiveType Unary(UnaryExpr unary)
        {
            switch (unary.Operator.ToUpperInvariant())
            {
                case "+":
                    Require(Expression(unary.Operand), PrimitiveType.Integer);
                    return PrimitiveType.Integer;
                case "-":
                    // Neg alone wraps Int64.MinValue. A checked subtraction
                    // preserves the language's signed integer overflow semantics.
                    il.Emit(OpCodes.Ldc_I8, 0L);
                    Require(Expression(unary.Operand), PrimitiveType.Integer);
                    il.Emit(OpCodes.Sub_Ovf);
                    return PrimitiveType.Integer;
                case "NOT":
                    Require(Expression(unary.Operand), PrimitiveType.Boolean);
                    InvertBoolean();
                    return PrimitiveType.Boolean;
                default:
                    throw new UnsupportedRoutineException();
            }
        }

        private PrimitiveType Binary(BinaryExpr binary)
        {
            string operation = binary.Operator.ToUpperInvariant();
            if (operation is "AND" or "OR")
                return ShortCircuit(binary, operation == "OR");

            var left = Expression(binary.Left);
            var right = Expression(binary.Right);
            Require(right, left);
            switch (operation)
            {
                case "=":
                    il.Emit(OpCodes.Ceq);
                    return PrimitiveType.Boolean;
                case "<>":
                    il.Emit(OpCodes.Ceq);
                    InvertBoolean();
                    return PrimitiveType.Boolean;
            }

            Require(left, PrimitiveType.Integer);
            switch (operation)
            {
                case "+": il.Emit(OpCodes.Add_Ovf); break;
                case "-": il.Emit(OpCodes.Sub_Ovf); break;
                case "*": il.Emit(OpCodes.Mul_Ovf); break;
                case "\\": il.Emit(OpCodes.Div); break;
                case "MOD":
                    if (binary.Right is LiteralExpr { Value: long literal } && literal != 0 && literal != -1)
                        il.Emit(OpCodes.Rem);
                    else
                        Remainder();
                    break;
                case "<":
                    il.Emit(OpCodes.Clt);
                    return PrimitiveType.Boolean;
                case ">":
                    il.Emit(OpCodes.Cgt);
                    return PrimitiveType.Boolean;
                case "<=":
                    il.Emit(OpCodes.Cgt);
                    InvertBoolean();
                    return PrimitiveType.Boolean;
                case ">=":
                    il.Emit(OpCodes.Clt);
                    InvertBoolean();
                    return PrimitiveType.Boolean;
                default:
                    throw new UnsupportedRoutineException();
            }
            return PrimitiveType.Integer;
        }

        private PrimitiveType ShortCircuit(BinaryExpr binary, bool isOr)
        {
            Require(Expression(binary.Left), PrimitiveType.Boolean);
            var shortCircuit = il.DefineLabel();
            var done = il.DefineLabel();
            il.Emit(isOr ? OpCodes.Brtrue : OpCodes.Brfalse, shortCircuit);
            Require(Expression(binary.Right), PrimitiveType.Boolean);
            il.Emit(OpCodes.Br, done);
            il.MarkLabel(shortCircuit);
            il.Emit(isOr ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.MarkLabel(done);
            return PrimitiveType.Boolean;
        }

        private void Remainder()
        {
            // CLR rem can overflow for Int64.MinValue Mod -1. GeoBasic returns
            // zero for every dividend when the divisor is -1.
            var minusOne = il.DefineLabel();
            var done = il.DefineLabel();
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I8, -1L);
            il.Emit(OpCodes.Beq, minusOne);
            il.Emit(OpCodes.Rem);
            il.Emit(OpCodes.Br, done);
            il.MarkLabel(minusOne);
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldc_I8, 0L);
            il.MarkLabel(done);
        }

        private void InvertBoolean()
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ceq);
        }
    }
}
