using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

/// <summary>Native execution of a verified, statically typed routine or loop.</summary>
internal sealed partial class NativeBlock
{
    private delegate VmValue EntryPoint(NativeBlockContext context);

    private readonly EntryPoint invoke;
    private bool disabled;
    internal IReadOnlyList<NativeBinding> Bindings { get; }
    internal IReadOnlyList<NativeCallSignature> Calls { get; }
    internal IReadOnlyList<SourceSpan> Locations { get; }

    private NativeBlock(EntryPoint invoke, Emitter emitter)
    {
        this.invoke = invoke;
        Bindings = emitter.Bindings;
        Calls = emitter.Calls;
        Locations = emitter.Locations;
    }

    internal static NativeBlock? TryCompileLoop(Stmt loop, Func<string, string?> outerType,
        Func<string, NativeCallSignature?> resolveCall, Func<string, bool>? isUnshadowedBuiltin = null,
        Func<string, bool>? isObjectType = null, string? ownerType = null,
        Func<string, string, bool, string?, int?>? resolveLiteralFieldSlot = null) => Compile(il =>
    {
        var emitter = new Emitter(il, null, outerType, resolveCall, isUnshadowedBuiltin, isObjectType, ownerType,
            resolveLiteralFieldSlot, checkCancellation: false);
        emitter.EmitLoop(loop);
        return emitter;
    });

    internal static NativeBlock? TryCompileRoutine(RoutineDecl routine, Func<string, NativeCallSignature?> resolveCall,
        Func<string, bool>? isUnshadowedBuiltin = null, Func<string, bool>? isObjectType = null,
        string? ownerType = null, IReadOnlyList<Stmt>? bodyOverride = null,
        Func<string, string, bool, string?, int?>? resolveLiteralFieldSlot = null, bool checkCancellation = false)
    {
        if (routine.TypeParameters is { Count: > 0 } || routine.VirtualKind == VirtualKind.Abstract ||
            ownerType is null && routine.VirtualKind != VirtualKind.None ||
            ownerType is not null && isObjectType?.Invoke(ownerType) != true)
            return null;
        return Compile(il =>
        {
            var result = routine.ReturnType is null ? ValueType.Nothing : ParseType(routine.ReturnType, isObjectType);
            var emitter = new Emitter(il, result, null, resolveCall, isUnshadowedBuiltin, isObjectType, ownerType,
                resolveLiteralFieldSlot, checkCancellation);
            emitter.EmitRoutine(routine, bodyOverride ?? routine.Body);
            return emitter;
        });
    }

    private static NativeBlock? Compile(Func<ILGenerator, Emitter> emit)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported || !RuntimeFeature.IsDynamicCodeCompiled)
            return null;
        try
        {
            var method = new DynamicMethod("GeoBasicNativeBlock", typeof(VmValue), [typeof(NativeBlockContext)],
                typeof(NativeBlock).Module, skipVisibility: true);
            var emitter = emit(method.GetILGenerator());
            return new NativeBlock(method.CreateDelegate<EntryPoint>(), emitter);
        }
        catch (UnsupportedBlockException)
        {
            return null;
        }
        catch (Exception error) when (error is NotSupportedException or InvalidProgramException or MethodAccessException)
        {
            return null;
        }
    }

    internal bool TryInvoke(NativeBlockContext context, out VmValue result)
    {
        result = default;
        context.Entered = false;
        context.FaultLocation = -1;
        if (disabled)
            return false;
        try
        {
            result = invoke(context);
            return true;
        }
        catch (Exception error) when (!context.Entered &&
            error is (NotSupportedException or InvalidProgramException or MethodAccessException))
        {
            // The dynamic method never entered its body. No effects may have
            // occurred, so the caller can safely execute the canonical VM.
            disabled = true;
            return false;
        }
        catch (OverflowException) when (context.Entered)
        {
            throw new BasicException(Locations[context.FaultLocation], "Integer overflow.");
        }
        catch (DivideByZeroException) when (context.Entered)
        {
            throw new BasicException(Locations[context.FaultLocation], "Division by zero.");
        }
        catch (ZeroStepException) when (context.Entered)
        {
            throw new BasicException(Locations[context.FaultLocation], "For Step cannot be zero.");
        }
    }

    private enum ValueType { Integer, Boolean, Double, String, IntegerArray, BooleanArray, DoubleArray, StringArray, IntegerList, IntegerDictionary, Object, ObjectArray, Nothing }
    private sealed class UnsupportedBlockException : Exception;
    private sealed class ZeroStepException : Exception;

    private static ValueType ParseType(string? name, Func<string, bool>? isObjectType = null) => name?.ToUpperInvariant() switch
    {
        "INTEGER" => ValueType.Integer,
        "BOOLEAN" => ValueType.Boolean,
        "DOUBLE" => ValueType.Double,
        "STRING" => ValueType.String,
        "INTEGER[]" => ValueType.IntegerArray,
        "BOOLEAN[]" => ValueType.BooleanArray,
        "DOUBLE[]" => ValueType.DoubleArray,
        "STRING[]" => ValueType.StringArray,
        "LIST(OF INTEGER)" => ValueType.IntegerList,
        "DICTIONARY(OF INTEGER,INTEGER)" or "DICTIONARY(OF INTEGER, INTEGER)" => ValueType.IntegerDictionary,
        _ when name is not null && isObjectType?.Invoke(name) == true => ValueType.Object,
        _ when name is not null && name.EndsWith("[]", StringComparison.Ordinal) &&
            isObjectType?.Invoke(name[..^2]) == true => ValueType.ObjectArray,
        _ => throw new UnsupportedBlockException()
    };

    private static string TypeName(ValueType type) => type switch
    {
        ValueType.Integer => "Integer",
        ValueType.Boolean => "Boolean",
        ValueType.Double => "Double",
        ValueType.String => "String",
        ValueType.IntegerArray => "Integer[]",
        ValueType.BooleanArray => "Boolean[]",
        ValueType.DoubleArray => "Double[]",
        ValueType.StringArray => "String[]",
        ValueType.IntegerList => "List(Of Integer)",
        ValueType.IntegerDictionary => "Dictionary(Of Integer,Integer)",
        ValueType.Object => "Object",
        _ => throw new UnsupportedBlockException()
    };

    private static Type ClrType(ValueType type) => type switch
    {
        ValueType.Integer => typeof(long),
        ValueType.Boolean => typeof(bool),
        ValueType.Double => typeof(double),
        ValueType.String => typeof(string),
        ValueType.IntegerList => typeof(BasicList),
        ValueType.IntegerDictionary => typeof(BasicDictionary),
        ValueType.Object => typeof(Interpreter.ObjectInstance),
        ValueType.IntegerArray or ValueType.BooleanArray or ValueType.DoubleArray or ValueType.StringArray or ValueType.ObjectArray or ValueType.Nothing => typeof(BasicArray),
        _ => throw new UnsupportedBlockException()
    };

    private static bool IsArray(ValueType type) => type is ValueType.IntegerArray or ValueType.BooleanArray or ValueType.DoubleArray or ValueType.StringArray or ValueType.ObjectArray;
    private static bool IsCollection(ValueType type) => type is ValueType.IntegerList or ValueType.IntegerDictionary;
    private static bool IsReference(ValueType type) => IsArray(type) || IsCollection(type) || type == ValueType.Object;
    private static bool IsNumber(ValueType type) => type is ValueType.Integer or ValueType.Double;

    private static ValueType ElementType(ValueType type) => type switch
    {
        ValueType.IntegerArray => ValueType.Integer,
        ValueType.BooleanArray => ValueType.Boolean,
        ValueType.DoubleArray => ValueType.Double,
        ValueType.StringArray => ValueType.String,
        ValueType.ObjectArray => ValueType.Object,
        _ => throw new UnsupportedBlockException()
    };

    private static ValueType ArrayType(ValueType type) => type switch
    {
        ValueType.Integer => ValueType.IntegerArray,
        ValueType.Boolean => ValueType.BooleanArray,
        ValueType.Double => ValueType.DoubleArray,
        ValueType.String => ValueType.StringArray,
        ValueType.Object => ValueType.ObjectArray,
        _ => throw new UnsupportedBlockException()
    };

    private static void Require(ValueType actual, ValueType expected)
    {
        if (actual != expected)
            throw new UnsupportedBlockException();
    }

    private static double Divide(double dividend, double divisor)
    {
        if (divisor == 0)
            throw new DivideByZeroException();
        return dividend / divisor;
    }

    private static long Remainder(long dividend, long divisor) => divisor == -1 ? 0L : dividend % divisor;

    private sealed partial class Emitter(ILGenerator il, ValueType? returnType, Func<string, string?>? outerType,
        Func<string, NativeCallSignature?> resolveCall, Func<string, bool>? isUnshadowedBuiltin,
        Func<string, bool>? isObjectType, string? ownerType,
        Func<string, string, bool, string?, int?>? resolveLiteralFieldSlot, bool checkCancellation)
    {
        private ILGenerator Generator => il;
        private ValueType ParseType(string? name) => NativeBlock.ParseType(name, isObjectType);
        private sealed class Local(ValueType type, LocalBuilder storage, int bindingIndex = -1)
        {
            internal ValueType Type { get; } = type;
            internal LocalBuilder Storage { get; } = storage;
            internal int BindingIndex { get; } = bindingIndex;
            internal bool Written { get; set; }
        }

        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static MethodInfo ContextMethod(string name) => typeof(NativeBlockContext).GetMethod(name, Members)
            ?? throw new InvalidOperationException($"Missing native context method '{name}'.");
        private static MethodInfo ValueMethod(string name) => typeof(VmValue).GetMethod(name, Members)!;
        private static MethodInfo ValueGetter(string name) => typeof(VmValue).GetProperty(name, Members)!.GetMethod!;
        private static MethodInfo BlockMethod(string name) => typeof(NativeBlock).GetMethod(name, Members)!;
        private static MethodInfo ContextSetter(string name) => typeof(NativeBlockContext).GetProperty(name, Members)!.SetMethod!;

        private sealed record InlineReturn(ValueType Type, LocalBuilder Storage, Label Exit);

        // Keep block size bounded and leave larger leaf routines on the existing
        // typed delegate path. Each syntactic inline site has independent locals.
        private const int MaxInlineNodes = 96;
        private const int MaxInlineSites = 16;
        private int inlineSites;
        private InlineReturn? inlineReturn;
        private Stack<Dictionary<string, Local>> scopes = new();
        private readonly Dictionary<string, Local> external = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Local> externalLocals = [];
        private readonly List<NativeBinding> bindings = [];
        private readonly List<NativeCallSignature> calls = [];
        private readonly List<SourceSpan> locations = [];
        private readonly Dictionary<SourceSpan, int> locationIndexes = [];

        internal IReadOnlyList<NativeBinding> Bindings => bindings.ToArray();
        internal IReadOnlyList<NativeCallSignature> Calls => calls.ToArray();
        internal IReadOnlyList<SourceSpan> Locations => locations.ToArray();

        internal void EmitLoop(Stmt loop)
        {
            var preload = il.DefineLabel();
            var start = il.DefineLabel();
            il.Emit(OpCodes.Br, preload);
            il.MarkLabel(start);
            // Keep the branch target outside the protected region.
            il.Emit(OpCodes.Nop);
            il.BeginExceptionBlock();
            EnterScope();
            switch (loop)
            {
                case WhileStmt condition: While(condition); break;
                case ForStmt counted: For(counted); break;
                case ForEachStmt each: ForEachObject(each); break;
                default: throw new UnsupportedBlockException();
            }
            ExitScope();
            il.BeginFinallyBlock();
            foreach (var local in externalLocals.Where(local => local.Written))
                WriteBinding(local);
            il.EndExceptionBlock();
            var empty = il.DeclareLocal(typeof(VmValue));
            il.Emit(OpCodes.Ldloc, empty);
            il.Emit(OpCodes.Ret);
            EmitPreload(preload, start);
        }

        internal void EmitRoutine(RoutineDecl routine, IReadOnlyList<Stmt> body)
        {
            EnterScope();
            foreach (var parameter in routine.Parameters)
            {
                var local = BindExternal(parameter.Name, ParseType(parameter.TypeName), parameter.TypeName);
                if (!scopes.Peek().TryAdd(parameter.Name, local))
                    throw new UnsupportedBlockException();
            }
            var preload = il.DefineLabel();
            var start = il.DefineLabel();
            il.Emit(OpCodes.Br, preload);
            il.MarkLabel(start);
            if (!Statements(body) && returnType != ValueType.Nothing)
                throw new UnsupportedBlockException();
            ExitScope();
            // A final control-flow label may be unreachable, but still needs a
            // valid terminator before the entry preload code.
            EmitDefault(returnType!.Value);
            EmitValue(returnType.Value);
            il.Emit(OpCodes.Ret);
            EmitPreload(preload, start);
        }

        private void EmitPreload(Label preload, Label start)
        {
            il.MarkLabel(preload);
            EmitCancellationCheckpoint();
            foreach (var local in externalLocals)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, local.BindingIndex);
                il.Emit(OpCodes.Call, ContextMethod(local.Type switch
                {
                    ValueType.Integer => "ReadInteger",
                    ValueType.Boolean => "ReadBoolean",
                    ValueType.Double => "ReadDouble",
                    ValueType.String => "ReadString",
                    ValueType.IntegerList => "ReadIntegerList",
                    ValueType.IntegerDictionary => "ReadIntegerDictionary",
                    ValueType.Object => "ReadObject",
                    _ => "ReadArray"
                }));
                il.Emit(OpCodes.Stloc, local.Storage);
            }
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Call, ContextSetter(nameof(NativeBlockContext.Entered)));
            il.Emit(OpCodes.Br, start);
        }

        private void WriteBinding(Local local)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, local.BindingIndex);
            il.Emit(OpCodes.Ldloc, local.Storage);
            il.Emit(OpCodes.Call, ContextMethod(local.Type switch
            {
                ValueType.Integer => "WriteInteger",
                ValueType.Boolean => "WriteBoolean",
                ValueType.Double => "WriteDouble",
                ValueType.String => "WriteString",
                ValueType.IntegerList => "WriteIntegerList",
                ValueType.IntegerDictionary => "WriteIntegerDictionary",
                ValueType.Object => "WriteObject",
                _ => "WriteArray"
            }));
        }

        private void EnterScope() => scopes.Push(new Dictionary<string, Local>(StringComparer.OrdinalIgnoreCase));
        private void ExitScope() => scopes.Pop();

        private Local Declare(string name, ValueType type)
        {
            var local = new Local(type, il.DeclareLocal(ClrType(type)));
            if (!scopes.Peek().TryAdd(name, local))
                throw new UnsupportedBlockException();
            return local;
        }

        private Local BindExternal(string name, ValueType type, string? declaredType = null)
        {
            if (external.TryGetValue(name, out var existing))
            {
                Require(existing.Type, type);
                return existing;
            }
            var local = new Local(type, il.DeclareLocal(ClrType(type)), bindings.Count);
            bindings.Add(new NativeBinding(name, type is ValueType.Object or ValueType.ObjectArray
                ? declaredType ?? throw new UnsupportedBlockException() : TypeName(type)));
            externalLocals.Add(local);
            external.Add(name, local);
            return local;
        }

        private Local Find(string name)
        {
            foreach (var scope in scopes)
                if (scope.TryGetValue(name, out var local))
                    return local;
            // A standalone inlined routine cannot see the caller's scope.
            if (inlineReturn is not null || outerType is null)
                throw new UnsupportedBlockException();
            if (external.TryGetValue(name, out var binding))
                return binding;
            var declaredType = outerType(name);
            return BindExternal(name, ParseType(declaredType), declaredType);
        }

        private void Store(Local local)
        {
            il.Emit(OpCodes.Stloc, local.Storage);
            local.Written = true;
        }

        private int Location(SourceSpan span)
        {
            if (locationIndexes.TryGetValue(span, out int index))
                return index;
            index = locations.Count;
            locations.Add(span);
            locationIndexes.Add(span, index);
            return index;
        }

        private void FaultAt(SourceSpan span)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, Location(span));
            il.Emit(OpCodes.Call, ContextSetter(nameof(NativeBlockContext.FaultLocation)));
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
                    ValueType type;
                    if (declaration.Initializer is { } initializer)
                    {
                        var actual = Expression(initializer);
                        type = declaration.TypeName is null ? actual : ParseType(declaration.TypeName);
                        Convert(actual, type);
                    }
                    else
                    {
                        type = ParseType(declaration.TypeName);
                        EmitDefault(type);
                    }
                    if (type == ValueType.Nothing)
                        throw new UnsupportedBlockException();
                    Store(Declare(declaration.Name, type));
                    return false;
                }
                case AssignStmt { Target: NameExpr name } assignment:
                {
                    var local = Find(name.Name);
                    Convert(Expression(assignment.Value), local.Type);
                    Store(local);
                    return false;
                }
                case AssignStmt { Target: IndexExpr index } assignment:
                    IndexWrite(index, assignment.Value);
                    return false;
                case AssignStmt { Target: MemberExpr member } assignment:
                    ObjectMemberWrite(member, assignment.Value);
                    return false;
                case ExprStmt { Expression: CallExpr call }:
                    if (Call(call) != ValueType.Nothing)
                        il.Emit(OpCodes.Pop);
                    return false;
                case ReturnStmt { Value: not null } returned when inlineReturn is { } target:
                    Convert(Expression(returned.Value), target.Type);
                    il.Emit(OpCodes.Stloc, target.Storage);
                    il.Emit(OpCodes.Br, target.Exit);
                    return true;
                case ReturnStmt { Value: not null } returned when returnType is not null:
                    Convert(Expression(returned.Value), returnType.Value);
                    EmitValue(returnType.Value);
                    il.Emit(OpCodes.Ret);
                    return true;
                case ReturnStmt { Value: null } when returnType == ValueType.Nothing && inlineReturn is null:
                    il.Emit(OpCodes.Ldnull);
                    EmitValue(ValueType.Nothing);
                    il.Emit(OpCodes.Ret);
                    return true;
                case IfStmt conditional:
                    return Conditional(conditional);
                case WhileStmt loop:
                    While(loop);
                    return false;
                case ForStmt loop:
                    For(loop);
                    return false;
                case ForEachStmt loop:
                    ForEachObject(loop);
                    return false;
                case ExitStmt exit:
                    il.Emit(OpCodes.Br, NamedLoop(exit.Loop).Exit);
                    return true;
                case ContinueStmt next:
                    il.Emit(OpCodes.Br, NamedLoop(next.Loop).Next);
                    return true;
                default:
                    throw new UnsupportedBlockException();
            }
        }

        private void EmitDefault(ValueType type)
        {
            switch (type)
            {
                case ValueType.Integer: il.Emit(OpCodes.Ldc_I8, 0L); break;
                case ValueType.Boolean: il.Emit(OpCodes.Ldc_I4_0); break;
                case ValueType.Double: il.Emit(OpCodes.Ldc_R8, 0d); break;
                case ValueType.String: il.Emit(OpCodes.Ldstr, string.Empty); break;
                case ValueType.IntegerArray or ValueType.BooleanArray or ValueType.DoubleArray or ValueType.StringArray
                    or ValueType.IntegerList or ValueType.IntegerDictionary or ValueType.Object or ValueType.ObjectArray or ValueType.Nothing:
                    il.Emit(OpCodes.Ldnull);
                    break;
                default: throw new UnsupportedBlockException();
            }
        }

        private void Convert(ValueType actual, ValueType target)
        {
            if (actual == target || actual == ValueType.Nothing && IsReference(target))
                return;
            if (actual == ValueType.Integer && target == ValueType.Double)
            {
                il.Emit(OpCodes.Conv_R8);
                return;
            }
            throw new UnsupportedBlockException();
        }

        private void EmitValue(ValueType type) => il.Emit(OpCodes.Call, ValueMethod(type switch
        {
            ValueType.Integer => nameof(VmValue.FromInteger),
            ValueType.Boolean => nameof(VmValue.FromBoolean),
            ValueType.Double => nameof(VmValue.FromDouble),
            _ => nameof(VmValue.FromObject)
        }));

        private bool Conditional(IfStmt conditional)
        {
            Require(Expression(conditional.Condition), ValueType.Boolean);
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

        // A compiled region can begin inside the loop that a statement names. The VM then runs the region.
        private (string Kind, Label Next, Label Exit) NamedLoop(string kind)
        {
            foreach (var loop in loops)
                if (loop.Kind == kind)
                    return loop;
            throw new UnsupportedBlockException();
        }

        private void LoopBody(string kind, IReadOnlyList<Stmt> body, Label next, Label exit)
        {
            loops.Push((kind, next, exit));
            ScopedStatements(body);
            loops.Pop();
        }

        private void EmitCancellationCheckpoint()
        {
            if (!checkCancellation)
                return;
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, ContextMethod(nameof(NativeBlockContext.CheckCancellation)));
        }

        private void While(WhileStmt loop)
        {
            var test = il.DefineLabel();
            var done = il.DefineLabel();
            il.MarkLabel(test);
            EmitCancellationCheckpoint();
            Require(Expression(loop.Condition), ValueType.Boolean);
            il.Emit(OpCodes.Brfalse, done);
            LoopBody("While", loop.Body, test, done);
            il.Emit(OpCodes.Br, test);
            il.MarkLabel(done);
        }

        private LocalBuilder IntegerTemporary(Expr expression)
        {
            Require(Expression(expression), ValueType.Integer);
            var storage = il.DeclareLocal(typeof(long));
            il.Emit(OpCodes.Stloc, storage);
            return storage;
        }

        private void For(ForStmt loop)
        {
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
                step = IntegerTemporary(loop.Step);

            long? constantStep = loop.Step switch { null => 1L, LiteralExpr { Value: long value } => value, _ => null };
            if (constantStep is null || constantStep == 0)
            {
                var nonzero = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, step);
                il.Emit(OpCodes.Brtrue, nonzero);
                FaultAt(loop.Span);
                il.Emit(OpCodes.Newobj, typeof(ZeroStepException).GetConstructor(Type.EmptyTypes)!);
                il.Emit(OpCodes.Throw);
                il.MarkLabel(nonzero);
            }

            EnterScope();
            var variable = loop.TypeName is not null ? Declare(loop.Variable, ParseType(loop.TypeName)) : Find(loop.Variable);
            Require(variable.Type, ValueType.Integer);
            il.Emit(OpCodes.Ldloc, start);
            Store(variable);

            var test = il.DefineLabel();
            var next = il.DefineLabel();
            var done = il.DefineLabel();
            if (constantStep is long constant && constant != 0)
            {
                il.MarkLabel(test);
                EmitCancellationCheckpoint();
                il.Emit(OpCodes.Ldloc, variable.Storage);
                il.Emit(OpCodes.Ldloc, end);
                il.Emit(constant > 0 ? OpCodes.Bgt : OpCodes.Blt, done);
                LoopBody("For", loop.Body, next, done);
                il.MarkLabel(next);

                // Use the control variable's value after the body, which may
                // have changed it, and do not increment beyond its integer range.
                il.Emit(OpCodes.Ldloc, variable.Storage);
                il.Emit(OpCodes.Ldc_I8, constant > 0 ? long.MaxValue - constant : long.MinValue - constant);
                il.Emit(constant > 0 ? OpCodes.Bgt : OpCodes.Blt, done);
                il.Emit(OpCodes.Ldloc, variable.Storage);
                il.Emit(OpCodes.Ldc_I8, constant);
                il.Emit(OpCodes.Add);
                Store(variable);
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
            EmitCancellationCheckpoint();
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

            // Overflow on the automatic increment ends the For without changing
            // the last representable loop variable; overflow in its body faults.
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
            Store(variable);
            il.Emit(OpCodes.Br, test);
            il.MarkLabel(done);
            ExitScope();
        }

        private ValueType Expression(Expr expression)
        {
            switch (expression)
            {
                case LiteralExpr { Value: long number }:
                    il.Emit(OpCodes.Ldc_I8, number);
                    return ValueType.Integer;
                case LiteralExpr { Value: bool boolean }:
                    il.Emit(boolean ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                    return ValueType.Boolean;
                case LiteralExpr { Value: double number }:
                    il.Emit(OpCodes.Ldc_R8, number);
                    return ValueType.Double;
                case LiteralExpr { Value: string value }:
                    il.Emit(OpCodes.Ldstr, value);
                    return ValueType.String;
                case LiteralExpr { Value: null }:
                    il.Emit(OpCodes.Ldnull);
                    return ValueType.Nothing;
                case NameExpr { Name: var name } when name.Equals("Me", StringComparison.OrdinalIgnoreCase):
                case BaseExpr:
                    if (ownerType is null || isObjectType?.Invoke(ownerType) != true || inlineReturn is not null)
                        throw new UnsupportedBlockException();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, ContextMethod("ReadReceiver"));
                    return ValueType.Object;
                case NameExpr name:
                    var local = Find(name.Name);
                    il.Emit(OpCodes.Ldloc, local.Storage);
                    return local.Type;
                case UnaryExpr unary:
                    return Unary(unary);
                case BinaryExpr binary:
                    return Binary(binary);
                case NewArrayExpr array:
                    return NewArray(array);
                case NewExpr created:
                    return ParseType(created.TypeName) == ValueType.Object ? NewObject(created) : NewCollection(created);
                case CastExpr cast:
                    return ObjectCast(cast);
                case MemberExpr member:
                    return Member(member);
                case IndexExpr index:
                    return IndexRead(index);
                case CallExpr call:
                    return Call(call);
                default:
                    throw new UnsupportedBlockException();
            }
        }

        private ValueType NewArray(NewArrayExpr array)
        {
            var element = ParseType(array.ElementType);
            var type = ArrayType(element);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldstr, element == ValueType.Object ? array.ElementType : TypeName(element));
            Require(Expression(array.Length), ValueType.Integer);
            il.Emit(OpCodes.Ldc_I4, Location(array.Span));
            il.Emit(OpCodes.Call, ContextMethod(element == ValueType.Object ? "NewObjectArray" : "NewArray"));
            return type;
        }

        private ValueType Member(MemberExpr member)
        {
            if (IsCheckedObject(member.Receiver))
                return ObjectMemberRead(member);
            il.Emit(OpCodes.Ldarg_0);
            var receiver = Expression(member.Receiver);
            if (IsCollection(receiver))
                return CollectionMember(member, receiver);
            if (!IsArray(receiver) || !member.Name.Equals("Length", StringComparison.OrdinalIgnoreCase) || member.IsNullableArrayLength)
                throw new UnsupportedBlockException();
            il.Emit(OpCodes.Ldc_I4, Location(member.Receiver.Span));
            il.Emit(OpCodes.Call, ContextMethod("ArrayLength"));
            return ValueType.Integer;
        }

        private static string ElementMethod(ValueType type, bool write) =>
            (write ? "Write" : "Read") + TypeName(type) + "ArrayElement";

        private ValueType Call(CallExpr call)
        {
            if (TryStringBuiltin(call, out var stringResult))
                return stringResult;
            if (call.Callee is MemberExpr member && call.ReceiverRoutine is null && call.BoundBuiltinName is null)
                return IsCheckedObject(member.Receiver) ? ObjectCall(call, member) : CollectionCall(call);
            // Primitive delegates have no cancellation checkpoints.
            if (checkCancellation || call.Callee is not NameExpr name || call.BoundBuiltinName is not null || call.ReceiverRoutine is not null ||
                call.TypeArguments is { Count: > 0 })
                throw new UnsupportedBlockException();
            var signature = resolveCall(name.Name) ?? throw new UnsupportedBlockException();
            if (!string.Equals(signature.Name, name.Name, StringComparison.OrdinalIgnoreCase) ||
                signature.Parameters.Length != call.Arguments.Count)
                throw new UnsupportedBlockException();
            var parameterTypes = signature.Parameters.Select(ParseType).ToArray();
            var result = ParseType(signature.ReturnType);
            int callSite = calls.Count;
            calls.Add(signature with { CallSpan = call.Span });

            if (signature.Leaf is { } leaf && inlineSites < MaxInlineSites &&
                IsSmallPrimitiveLeaf(leaf, signature, parameterTypes, result))
            {
                inlineSites++;
                return InlineCall(call, leaf, parameterTypes, result);
            }

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, callSite);
            if (parameterTypes.Length == 1 && parameterTypes[0] == ValueType.Integer &&
                result is ValueType.Integer or ValueType.Boolean)
            {
                Require(Expression(call.Arguments[0]), ValueType.Integer);
                FaultAt(call.Span);
                il.Emit(OpCodes.Call, ContextMethod(result == ValueType.Boolean ? "CallIntegerPredicate" : "CallIntegerUnary"));
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, callSite);
                il.Emit(OpCodes.Ldc_I4, parameterTypes.Length);
                il.Emit(OpCodes.Call, ContextMethod("ArgumentSpace"));
                for (int i = 0; i < parameterTypes.Length; i++)
                {
                    il.Emit(OpCodes.Dup);
                    il.Emit(OpCodes.Ldc_I4, i);
                    Convert(Expression(call.Arguments[i]), parameterTypes[i]);
                    EmitValue(parameterTypes[i]);
                    il.Emit(OpCodes.Stelem, typeof(VmValue));
                }
                FaultAt(call.Span);
                il.Emit(OpCodes.Call, ContextMethod("Call"));
                ReadValue(result);
            }
            return result;
        }

        private ValueType InlineCall(CallExpr call, RoutineDecl leaf, ValueType[] parameterTypes, ValueType result)
        {
            // Each argument is evaluated exactly once in the caller's lexical
            // environment. Only after all arguments are evaluated can we enter
            // the standalone leaf's private lexical environment.
            var arguments = new Local[parameterTypes.Length];
            for (int i = 0; i < parameterTypes.Length; i++)
            {
                var type = parameterTypes[i];
                Convert(Expression(call.Arguments[i]), type);
                arguments[i] = new Local(type, il.DeclareLocal(ClrType(type)));
                il.Emit(OpCodes.Stloc, arguments[i].Storage);
            }

            var callerScopes = scopes;
            var callerReturn = inlineReturn;
            var target = new InlineReturn(result, il.DeclareLocal(ClrType(result)), il.DefineLabel());
            scopes = new();
            inlineReturn = target;
            try
            {
                EnterScope();
                for (int i = 0; i < leaf.Parameters.Count; i++)
                    if (!scopes.Peek().TryAdd(leaf.Parameters[i].Name, arguments[i]))
                        throw new UnsupportedBlockException();
                if (!Statements(leaf.Body))
                    throw new UnsupportedBlockException();
                ExitScope();
            }
            finally
            {
                scopes = callerScopes;
                inlineReturn = callerReturn;
            }
            il.MarkLabel(target.Exit);
            il.Emit(OpCodes.Ldloc, target.Storage);
            return result;
        }

        private static bool IsSmallPrimitiveLeaf(RoutineDecl leaf, NativeCallSignature signature,
            ValueType[] parameters, ValueType result)
        {
            // The resolver supplies a type-checked, verified primitive leaf.
            // Check its supported shape and budget before emitting anything so
            // an unsuitable leaf can retain the normal typed delegate path.
            if (leaf.VirtualKind != VirtualKind.None || leaf.TypeParameters is { Count: > 0 } ||
                parameters.Length > 4 || leaf.Parameters.Count != parameters.Length ||
                result is not (ValueType.Integer or ValueType.Boolean) ||
                !string.Equals(leaf.Name, signature.Name, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(leaf.ReturnType, TypeName(result), StringComparison.OrdinalIgnoreCase))
                return false;

            for (int i = 0; i < parameters.Length; i++)
                if (parameters[i] is not (ValueType.Integer or ValueType.Boolean) ||
                    !string.Equals(leaf.Parameters[i].TypeName, TypeName(parameters[i]), StringComparison.OrdinalIgnoreCase))
                    return false;

            int remaining = MaxInlineNodes;
            return leaf.Body.All(StatementFits);

            bool StatementFits(Stmt statement)
            {
                if (--remaining < 0)
                    return false;
                return statement switch
                {
                    DimStmt declaration => IsPrimitiveOrInferred(declaration.TypeName) &&
                        (declaration.Initializer is null || ExpressionFits(declaration.Initializer)),
                    AssignStmt { Target: NameExpr } assignment => ExpressionFits(assignment.Target) && ExpressionFits(assignment.Value),
                    ReturnStmt { Value: not null } returned => ExpressionFits(returned.Value),
                    IfStmt conditional => ExpressionFits(conditional.Condition) &&
                        conditional.Then.All(StatementFits) && conditional.Else.All(StatementFits),
                    WhileStmt loop => ExpressionFits(loop.Condition) && loop.Body.All(StatementFits),
                    ForStmt loop => IsPrimitiveOrInferred(loop.TypeName) && ExpressionFits(loop.Start) &&
                        ExpressionFits(loop.End) && (loop.Step is null || ExpressionFits(loop.Step)) && loop.Body.All(StatementFits),
                    _ => false
                };
            }

            bool ExpressionFits(Expr expression)
            {
                if (--remaining < 0)
                    return false;
                return expression switch
                {
                    LiteralExpr { Value: long or bool } => true,
                    NameExpr => true,
                    UnaryExpr unary => ExpressionFits(unary.Operand),
                    BinaryExpr binary => ExpressionFits(binary.Left) && ExpressionFits(binary.Right),
                    _ => false
                };
            }

            static bool IsPrimitiveOrInferred(string? type) => type is null ||
                type.Equals("Integer", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("Boolean", StringComparison.OrdinalIgnoreCase);
        }

        private void ReadValue(ValueType type)
        {
            var temporary = il.DeclareLocal(typeof(VmValue));
            il.Emit(OpCodes.Stloc, temporary);
            il.Emit(OpCodes.Ldloca, temporary);
            if (IsReference(type) || type == ValueType.String)
            {
                il.Emit(OpCodes.Call, ValueMethod(nameof(VmValue.ToObject)));
                il.Emit(OpCodes.Castclass, ClrType(type));
            }
            else
                il.Emit(OpCodes.Call, ValueGetter(type switch
                {
                    ValueType.Integer => nameof(VmValue.IntegerValue),
                    ValueType.Boolean => nameof(VmValue.BooleanValue),
                    ValueType.Double => nameof(VmValue.DoubleValue),
                    _ => throw new UnsupportedBlockException()
                }));
        }

        private ValueType Unary(UnaryExpr unary)
        {
            var operand = Expression(unary.Operand);
            switch (unary.Operator.ToUpperInvariant())
            {
                case "+" when IsNumber(operand):
                    return operand;
                case "-" when operand == ValueType.Double:
                    il.Emit(OpCodes.Neg);
                    return operand;
                case "-" when operand == ValueType.Integer:
                    var temporary = il.DeclareLocal(typeof(long));
                    il.Emit(OpCodes.Stloc, temporary);
                    il.Emit(OpCodes.Ldc_I8, 0L);
                    il.Emit(OpCodes.Ldloc, temporary);
                    FaultAt(unary.Span);
                    il.Emit(OpCodes.Sub_Ovf);
                    return operand;
                case "NOT" when operand == ValueType.Boolean:
                    InvertBoolean();
                    return operand;
                default:
                    throw new UnsupportedBlockException();
            }
        }

        private ValueType Binary(BinaryExpr binary)
        {
            string operation = binary.Operator.ToUpperInvariant();
            if (operation is "AND" or "OR")
                return ShortCircuit(binary, operation == "OR");

            var left = Expression(binary.Left);
            var right = Expression(binary.Right);
            if (IsNumber(left) && IsNumber(right))
                return NumericBinary(binary, operation, left, right);

            if (left == ValueType.String && right == ValueType.String)
                return StringBinary(operation);

            bool equalReferences = left == right && (IsReference(left) || left == ValueType.Nothing) ||
                left == ValueType.Nothing && IsReference(right) || right == ValueType.Nothing && IsReference(left);
            if ((left == ValueType.Boolean && right == ValueType.Boolean || equalReferences) && operation is "=" or "<>")
            {
                il.Emit(OpCodes.Ceq);
                if (operation == "<>")
                    InvertBoolean();
                return ValueType.Boolean;
            }
            throw new UnsupportedBlockException();
        }

        private ValueType NumericBinary(BinaryExpr binary, string operation, ValueType left, ValueType right)
        {
            bool floating = left == ValueType.Double || right == ValueType.Double || operation == "/";
            if (floating)
                PromoteNumbers(left, right);
            switch (operation)
            {
                case "=": il.Emit(OpCodes.Ceq); return ValueType.Boolean;
                case "<>": il.Emit(OpCodes.Ceq); InvertBoolean(); return ValueType.Boolean;
                case "<": il.Emit(OpCodes.Clt); return ValueType.Boolean;
                case ">": il.Emit(OpCodes.Cgt); return ValueType.Boolean;
                case "<=": il.Emit(floating ? OpCodes.Cgt_Un : OpCodes.Cgt); InvertBoolean(); return ValueType.Boolean;
                case ">=": il.Emit(floating ? OpCodes.Clt_Un : OpCodes.Clt); InvertBoolean(); return ValueType.Boolean;
                case "+": case "-": case "*":
                    if (!floating)
                        FaultAt(binary.Span);
                    il.Emit((operation, floating) switch
                    {
                        ("+", false) => OpCodes.Add_Ovf,
                        ("-", false) => OpCodes.Sub_Ovf,
                        ("*", false) => OpCodes.Mul_Ovf,
                        ("+", true) => OpCodes.Add,
                        ("-", true) => OpCodes.Sub,
                        _ => OpCodes.Mul
                    });
                    return floating ? ValueType.Double : ValueType.Integer;
                case "/":
                    FaultAt(binary.Span);
                    il.Emit(OpCodes.Call, BlockMethod(nameof(Divide)));
                    return ValueType.Double;
                case "\\" when !floating:
                    FaultAt(binary.Span);
                    il.Emit(OpCodes.Div);
                    return ValueType.Integer;
                case "MOD" when !floating:
                    if (binary.Right is LiteralExpr { Value: long literal } && literal != 0 && literal != -1)
                        il.Emit(OpCodes.Rem);
                    else
                    {
                        FaultAt(binary.Span);
                        il.Emit(OpCodes.Call, BlockMethod(nameof(Remainder)));
                    }
                    return ValueType.Integer;
                default:
                    throw new UnsupportedBlockException();
            }
        }

        private void PromoteNumbers(ValueType left, ValueType right)
        {
            if (right == ValueType.Integer)
                il.Emit(OpCodes.Conv_R8);
            if (left == ValueType.Integer)
            {
                var temporary = il.DeclareLocal(typeof(double));
                il.Emit(OpCodes.Stloc, temporary);
                il.Emit(OpCodes.Conv_R8);
                il.Emit(OpCodes.Ldloc, temporary);
            }
        }

        private ValueType ShortCircuit(BinaryExpr binary, bool isOr)
        {
            Require(Expression(binary.Left), ValueType.Boolean);
            var shortCircuit = il.DefineLabel();
            var done = il.DefineLabel();
            il.Emit(isOr ? OpCodes.Brtrue : OpCodes.Brfalse, shortCircuit);
            Require(Expression(binary.Right), ValueType.Boolean);
            il.Emit(OpCodes.Br, done);
            il.MarkLabel(shortCircuit);
            il.Emit(isOr ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            il.MarkLabel(done);
            return ValueType.Boolean;
        }

        private void InvertBoolean()
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ceq);
        }
    }
}
