namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private sealed class BytecodeFrame
        {
            internal Stack<StackValue> Values { get; } = new();
            internal Stack<Scope> Scopes { get; } = new();
            internal Stack<ForFrame> Loops { get; } = new();
            internal Stack<ForEachFrame> Collections { get; } = new();
            private Cell?[] localSlots = [];
            private int[] occupiedSlots = [];
            private VmValue[] arguments = [];
            private int occupiedCount;

            internal Cell?[] LocalSlots => localSlots;

            internal void Prepare(int count)
            {
                if (localSlots.Length < count)
                {
                    localSlots = new Cell?[count];
                    occupiedSlots = new int[count];
                }
            }

            internal Cell CacheLocal(int slot, Cell cell)
            {
                if (localSlots[slot] is null)
                    occupiedSlots[occupiedCount++] = slot;
                localSlots[slot] = cell;
                return cell;
            }

            // A nested scope may shadow a name. Clear only bindings used since the
            // preceding scope transition, independent of the size of the whole body.
            internal void InvalidateLocals()
            {
                for (int i = 0; i < occupiedCount; i++)
                    localSlots[occupiedSlots[i]] = null;
                occupiedCount = 0;
            }

            internal Span<VmValue> ArgumentSpace(int count)
            {
                if (arguments.Length < count)
                    arguments = new VmValue[count];
                return arguments.AsSpan(0, count);
            }

            internal void Reset()
            {
                Values.Clear();
                Scopes.Clear();
                Loops.Clear();
                Collections.Clear();
                InvalidateLocals();
                Array.Clear(arguments);
            }
        }

        // Each asynchronous worker owns a separate Execution and frame pool. Returned
        // frames release references even when execution unwinds with an exception.
        private readonly Stack<BytecodeFrame> freeBytecodeFrames = new();

        private BytecodeFrame RentBytecodeFrame(int slotCount)
        {
            var frame = freeBytecodeFrames.TryPop(out var reusable) ? reusable : new BytecodeFrame();
            frame.Prepare(slotCount);
            return frame;
        }

        private void ReturnBytecodeFrame(BytecodeFrame frame)
        {
            frame.Reset();
            freeBytecodeFrames.Push(frame);
        }

        private sealed class BoundRoutineCall(RoutineDecl routine, BytecodeBody? body, string key)
        {
            internal RoutineDecl Routine { get; } = routine;
            internal BytecodeBody? Body { get; } = body;
            internal string Key { get; } = key;
            private PrimitiveRoutine? primitive;
            private bool attempted;
            private PreparedNativeBlock? complex;
            private bool attemptedComplex;
            private ClrClassRoutine? directClass;
            private bool attemptedDirectClass;

            internal PrimitiveRoutine? GetPrimitive()
            {
                if (!attempted)
                {
                    attempted = true;
                    if (Body is not null)
                        primitive = PrimitiveRoutine.TryCompile(Routine);
                }
                return primitive;
            }

            internal PreparedNativeBlock? GetComplex(Execution execution)
            {
                if (!attemptedComplex)
                {
                    attemptedComplex = true;
                    if (Body is not null)
                        complex = execution.PrepareNativeBlock(NativeBlock.TryCompileRoutine(Routine,
                            execution.ResolveNativeLeaf, execution.IsUnshadowedBuiltin, execution.IsNativeObjectType,
                            resolveLiteralFieldSlot: execution.ResolveLiteralFieldSlot,
                            checkCancellation: execution.workerCancellation.CanBeCanceled));
                }
                return complex;
            }

            internal void DisableComplex() => complex = null;

            internal ClrClassRoutine? GetDirectClass(Execution execution)
            {
                if (!attemptedDirectClass)
                {
                    attemptedDirectClass = true;
                    if (Body is not null)
                        directClass = ClrClassCompiler.TryCompile(Routine, execution.classes,
                            (owner, method) => execution.compiledBodies.ContainsKey(BytecodeKeys.Routine(owner, method)),
                            execution.IsUnshadowedBuiltin);
                }
                return directClass;
            }
        }

        private readonly Dictionary<RoutineDecl, BoundRoutineCall> routineCallTargets =
            new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<BytecodeBody, BoundRoutineCall?[]> bytecodeCallTargets =
            new(ReferenceEqualityComparer.Instance);

        private readonly record struct CachedMember(ObjectLayout? Layout, ClassDecl? BaseOwner, BoundMember? Member);

        // Two entries cover common polymorphic call sites, including alternating
        // derived classes. Cache declarations, never instance storage.
        private struct ObjectMemberCache
        {
            private CachedMember first;
            private CachedMember second;

            internal BoundMember Resolve(ObjectInstance instance, string name, bool baseAccess, Scope scope, SourceSpan span)
            {
                var layout = instance.Layout;
                var baseOwner = baseAccess ? scope.DeclaringClass : null;
                if (ReferenceEquals(first.Layout, layout) && ReferenceEquals(first.BaseOwner, baseOwner))
                    return first.Member!;
                if (ReferenceEquals(second.Layout, layout) && ReferenceEquals(second.BaseOwner, baseOwner))
                    return second.Member!;
                var bound = ResolveMember(instance, name, baseAccess, scope, span);
                second = first;
                first = new CachedMember(layout, baseOwner, bound);
                return bound;
            }
        }

        private readonly Dictionary<BytecodeBody, ObjectMemberCache[]> bytecodeMemberCaches =
            new(ReferenceEqualityComparer.Instance);

        private ObjectMemberCache[] BindObjectMemberCaches(BytecodeBody body, int count)
        {
            if (count == 0)
                return [];
            if (!bytecodeMemberCaches.TryGetValue(body, out var caches))
            {
                caches = new ObjectMemberCache[count];
                bytecodeMemberCaches.Add(body, caches);
            }
            return caches;
        }

        private void InvalidateBytecodeCallTargets()
        {
            routineCallTargets.Clear();
            bytecodeCallTargets.Clear();
            bytecodeMemberCaches.Clear();
            nativeLoopBlocks.Clear();
            nativeObjectEligibility.Clear();
        }

        private BoundRoutineCall?[] BindBytecodeCalls(BytecodeBody body, BytecodeExecutionPlan plan)
        {
            if (bytecodeCallTargets.TryGetValue(body, out var existing))
                return existing;

            var targets = new BoundRoutineCall?[plan.Instructions.Length];
            for (int i = 0; i < plan.Instructions.Length; i++)
            {
                var instruction = plan.Instructions[i];
                if (instruction.Code != OpCode.CallRoutine || instruction.Flag ||
                    !routines.TryGetValue(instruction.Text!, out var routine))
                    continue;

                targets[i] = BindRoutineCall(routine);
            }
            bytecodeCallTargets.Add(body, targets);
            return targets;
        }

        private BoundRoutineCall BindRoutineCall(RoutineDecl routine)
        {
            if (!routineCallTargets.TryGetValue(routine, out var target))
            {
                var key = BytecodeKeys.Routine(null, routine);
                compiledBodies.TryGetValue(key, out var code);
                target = new BoundRoutineCall(routine, code, key);
                routineCallTargets.Add(routine, target);
            }
            return target;
        }

        private VmValue InvokeBoundRoutine(BoundRoutineCall target, ReadOnlySpan<VmValue> arguments, SourceSpan span)
        {
            CheckAsyncCancellation();
            EnterRoutine(span);
            bool debugFrame = false;
            bool suppressNative = false;
            try
            {
                // A native leaf cannot dispatch callbacks or report source stepping. Only
                // use it in an unobserved, non-cancellable synchronous execution. If a
                // checked operation fails, the VM produces the precise diagnostic.
                if (CanRunNativeBlock)
                {
                    var primitive = target.GetPrimitive();
                    if (primitive is not null)
                    {
                        if (primitive.TryInvoke(arguments, out var result))
                            return result;
                        nativeSuppressionDepth++;
                        suppressNative = true;
                    }
                    else if (TryRunDirectClassRoutine(target, arguments, out var result) ||
                        TryRunNativeRoutine(target, arguments, out result))
                        return result;
                }
                // The worker routine emitter installs cancellation checkpoints.
                else if (CanRunWorkerNativeRoutine && TryRunNativeRoutine(target, arguments, out var workerResult))
                    return workerResult;

                var scope = InstanceScope(null);
                var routine = target.Routine;
                for (int i = 0; i < routine.Parameters.Count; i++)
                {
                    var parameter = routine.Parameters[i];
                    scope.DeclareVmValue(parameter.Name, parameter.TypeName, arguments[i]);
                }

                if (debugger is not null)
                {
                    PushDebugFrame(DebugRoutineName(target.Key), routine.Body.Count > 0 ? routine.Body[0].Span : span, scope);
                    debugFrame = true;
                }
                var value = target.Body is { } body
                    ? ExecuteBytecodeValue(body, scope)
                    : VmValue.FromObject(ExecuteBody(routine.Body, scope));
                if (routine.ReturnType is null)
                    return default;
                if (value.Kind == VmValueKind.Integer && DecimalSupport.IsDecimal(routine.ReturnType))
                    return VmValue.FromObject((decimal)value.IntegerValue);
                if (value.Kind == VmValueKind.Integer &&
                    routine.ReturnType.Equals("Double", StringComparison.OrdinalIgnoreCase))
                    return VmValue.FromDouble(value.IntegerValue);
                return value.Copy();
            }
            finally
            {
                if (debugFrame)
                    PopDebugFrame();
                if (suppressNative)
                    nativeSuppressionDepth--;
                routineDepth--;
            }
        }

        private bool TryRunDirectClassRoutine(BoundRoutineCall target, ReadOnlySpan<VmValue> arguments,
            out VmValue result)
        {
            result = default;
            // The generated call chain does not revisit the VM's stack guard.
            // Let a deeply nested ordinary activation retain the existing path.
            const int maxDirectEntryDepth = 64;
            if (routineDepth > maxDirectEntryDepth ||
                !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack() ||
                target.GetDirectClass(this) is not { } direct ||
                direct.MaximumNestedDepth > MaxRoutineDepth - routineDepth)
                return false;

            // The entry already owns its ordinary routine frame. The plan's
            // bound covers every further constructor and virtual call in the
            // closed, non-recursive object graph.
            return direct.TryInvoke(arguments, out result);
        }
    }
}
