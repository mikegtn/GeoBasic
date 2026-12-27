using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private sealed class PreparedNativeBlock(NativeBlock block, NativeCallSite[] calls)
        {
            internal NativeBlock Block { get; } = block;
            internal NativeCallSite[] Calls { get; } = calls;
            private readonly Stack<NativeBlockContext> available = new();

            internal NativeBlockContext Rent(Execution execution, Cell[] bindings, ClassDecl? owner = null,
                ObjectInstance? receiver = null)
            {
                if (!available.TryPop(out var context))
                    return new NativeBlockContext(bindings, Calls, Block.Locations, execution, owner, receiver);
                context.Activate(bindings, owner, receiver);
                return context;
            }

            internal void Return(NativeBlockContext context)
            {
                context.Release();
                // Keep ordinary warm call sites cached without retaining every
                // activation of a deeply recursive routine.
                if (available.Count < 8)
                    available.Push(context);
            }
        }

        private readonly Dictionary<NativeLoopRegion, PreparedNativeBlock?> nativeLoopBlocks =
            new(ReferenceEqualityComparer.Instance);

        private int nativeSuppressionDepth;
        private bool CanRunUnobservedNativeBlock => nativeSuppressionDepth == 0 && debugger is null && !HasPendingAsync;
        private bool CanRunNativeBlock => CanRunUnobservedNativeBlock && !ActiveCancellation.CanBeCanceled;
        private bool CanRunWorkerNativeRoutine => CanRunUnobservedNativeBlock &&
            workerCancellation.CanBeCanceled && !InTransaction;

        private bool IsUnshadowedBuiltin(string name) =>
            !routines.ContainsKey(name) && StandardLibrary.IsBuiltIn(name);

        private NativeCallSignature? ResolveNativeLeaf(string name)
        {
            if (!routines.TryGetValue(name, out var routine) || routine.ReturnType is null)
                return null;
            var target = BindRoutineCall(routine);
            if (target.Body is null || target.GetPrimitive() is null)
                return null;
            return new NativeCallSignature(routine.Name, routine.Parameters.Select(parameter => parameter.TypeName).ToArray(),
                routine.ReturnType) { Leaf = routine };
        }

        private PreparedNativeBlock? PrepareNativeBlock(NativeBlock? block)
        {
            if (block is null)
                return null;

            var calls = new NativeCallSite[block.Calls.Count];
            for (int i = 0; i < calls.Length; i++)
            {
                var signature = block.Calls[i];
                if (!routines.TryGetValue(signature.Name, out var routine))
                    return null;
                var target = BindRoutineCall(routine);
                if (target.GetPrimitive() is not { } primitive)
                    return null;
                calls[i] = new NativeCallSite(primitive, arguments => ReplayPrimitiveLeaf(target, arguments, signature.CallSpan));
            }
            return new PreparedNativeBlock(block, calls);
        }

        // Only a proven side-effect-free primitive leaf can be replayed on arithmetic
        // failure. Native blocks themselves are never replayed after execution begins.
        private VmValue ReplayPrimitiveLeaf(BoundRoutineCall target, ReadOnlySpan<VmValue> arguments, SourceSpan span)
        {
            CheckAsyncCancellation();
            EnterRoutine(span);
            nativeSuppressionDepth++;
            try
            {
                var scope = InstanceScope(null);
                var routine = target.Routine;
                for (int i = 0; i < routine.Parameters.Count; i++)
                {
                    var parameter = routine.Parameters[i];
                    scope.DeclareVmValue(parameter.Name, parameter.TypeName, arguments[i]);
                }
                return ExecuteBytecodeValue(target.Body!, scope);
            }
            finally
            {
                nativeSuppressionDepth--;
                routineDepth--;
            }
        }

        private bool HasNativeStackRoom(PreparedNativeBlock block) =>
            (block.Calls.Length == 0 || routineDepth < MaxRoutineDepth) && RuntimeHelpers.TryEnsureSufficientExecutionStack();

        private void PrepareMainNativeLoops(BytecodeBody body)
        {
            if (!CanRunNativeBlock)
                return;
            int coveredUntil = -1;
            foreach (var loop in NativeLoopCatalog.Get(body).OrderBy(loop => loop.Start))
            {
                if (loop.Start < coveredUntil || NativeLoopCatalog.GetTypes(loop.Syntax) is not { } types)
                    continue;
                var prepared = PrepareNativeBlock(NativeBlock.TryCompileLoop(loop.Syntax,
                    name => types.GetValueOrDefault(name), ResolveNativeLeaf, IsUnshadowedBuiltin, IsNativeObjectType,
                    resolveLiteralFieldSlot: ResolveLiteralFieldSlot));
                nativeLoopBlocks[loop] = prepared;
                if (prepared is not null)
                    coveredUntil = loop.End;
            }
        }

        private bool TryRunNativeLoop(NativeLoopRegion loop, Scope scope)
        {
            if (!CanRunNativeBlock)
                return false;
            if (!nativeLoopBlocks.TryGetValue(loop, out var prepared))
            {
                prepared = PrepareNativeBlock(NativeBlock.TryCompileLoop(loop.Syntax,
                    name => scope.TryFind(name)?.TypeName, ResolveNativeLeaf, IsUnshadowedBuiltin, IsNativeObjectType,
                    scope.DeclaringClass?.Name, resolveLiteralFieldSlot: ResolveLiteralFieldSlot));
                nativeLoopBlocks.Add(loop, prepared);
            }
            if (prepared is null || !HasNativeStackRoom(prepared))
                return false;

            var bindings = new Cell[prepared.Block.Bindings.Count];
            for (int i = 0; i < bindings.Length; i++)
            {
                var binding = prepared.Block.Bindings[i];
                if (scope.TryFind(binding.Name) is not { } cell ||
                    !cell.TypeName.Equals(binding.TypeName, StringComparison.OrdinalIgnoreCase))
                    return false;
                bindings[i] = cell;
            }

            var context = prepared.Rent(this, bindings, scope.DeclaringClass,
                scope.DeclaringClass is null ? null : scope.TryFind("Me")?.Value as ObjectInstance);
            try
            {
                if (prepared.Block.TryInvoke(context, out _))
                    return true;
                nativeLoopBlocks[loop] = null;
                return false;
            }
            finally
            {
                prepared.Return(context);
            }
        }

        private bool TryRunNativeRoutine(BoundRoutineCall target, ReadOnlySpan<VmValue> arguments, out VmValue result)
        {
            result = default;
            if (target.GetComplex(this) is not { } prepared || !HasNativeStackRoom(prepared))
                return false;
            var parameters = target.Routine.Parameters;
            if (prepared.Block.Bindings.Count != arguments.Length || parameters.Count != arguments.Length)
                return false;
            for (int i = 0; i < arguments.Length; i++)
            {
                var binding = prepared.Block.Bindings[i];
                var parameter = parameters[i];
                if (!binding.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase) ||
                    !binding.TypeName.Equals(parameter.TypeName, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            var context = prepared.Rent(this, []);
            try
            {
                context.LoadParameters(parameters, arguments);
                if (prepared.Block.TryInvoke(context, out result))
                    return true;
                target.DisableComplex();
                return false;
            }
            finally
            {
                prepared.Return(context);
            }
        }

        private bool TryRunNativeObjectRoutine(PreparedNativeBlock prepared, RoutineDecl routine, ClassDecl owner,
            ObjectInstance instance, ReadOnlySpan<VmValue> arguments, out VmValue result)
        {
            result = default;
            if (!HasNativeStackRoom(prepared) || prepared.Block.Bindings.Count != arguments.Length ||
                routine.Parameters.Count != arguments.Length)
                return false;
            for (int i = 0; i < arguments.Length; i++)
            {
                var binding = prepared.Block.Bindings[i];
                var parameter = routine.Parameters[i];
                if (!binding.Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase) ||
                    !binding.TypeName.Equals(parameter.TypeName, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            var context = prepared.Rent(this, [], owner, instance);
            try
            {
                context.LoadParameters(routine.Parameters, arguments);
                return prepared.Block.TryInvoke(context, out result);
            }
            finally
            {
                prepared.Return(context);
            }
        }
    }
}
