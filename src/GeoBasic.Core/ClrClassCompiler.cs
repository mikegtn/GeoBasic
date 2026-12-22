using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace GeoBasic.Core;

/// <summary>Compiles isolated verified BASIC classes and collections to collectible CLR execution code.</summary>
internal static class ClrClassCompiler
{
    internal static ClrClassRoutine? TryCompile(RoutineDecl routine, IReadOnlyDictionary<string, ClassDecl> classes,
        Func<ClassDecl, RoutineDecl, bool>? classMethodVerified = null, Func<string, bool>? isUnshadowedBuiltin = null)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported || !RuntimeFeature.IsDynamicCodeCompiled)
            return null;
        try
        {
            var plan = ClrClassPlan.Create(routine, classes, classMethodVerified, isUnshadowedBuiltin);
            var assembly = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("GeoBasic.NativeClasses." + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.RunAndCollect);
            var module = assembly.DefineDynamicModule("GeoBasic.NativeClasses");
            var (entry, generated) = plan.Emit(module);

            // Validate/JIT all executable members before publishing the plan. No
            // BASIC statements execute during this preflight.
            const BindingFlags declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var type in generated.Values)
            {
                foreach (var constructor in type.GetConstructors(declared))
                    RuntimeHelpers.PrepareMethod(constructor.MethodHandle);
                foreach (var method in type.GetMethods(declared))
                    if (!method.IsAbstract)
                        RuntimeHelpers.PrepareMethod(method.MethodHandle);
            }
            RuntimeHelpers.PrepareMethod(entry.MethodHandle);
            return ClrClassRoutine.Create(entry, generated, plan.Locations, plan.MaximumNestedDepth);
        }
        catch (ClrClassUnsupportedException)
        {
            return null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidProgramException or InvalidOperationException or
            NotSupportedException or MemberAccessException or TypeLoadException or System.Security.VerificationException)
        {
            // Dynamic code generation is optional. Compilation/JIT failures here
            // precede every BASIC side effect, so ordinary execution remains safe.
            return null;
        }
    }
}

internal sealed class ClrClassRoutine
{
    private delegate VmValue EntryInvoker(ReadOnlySpan<VmValue> arguments, ClrClassFaultContext context);

    private readonly EntryInvoker invoke;
    private readonly Type[] parameters;
    private readonly SourceSpan[] locations;
    private bool disabled;

    private ClrClassRoutine(EntryInvoker invoke, Type[] parameters, SourceSpan[] locations,
        IReadOnlyDictionary<string, Type> generatedTypes, int maximumNestedDepth)
    {
        this.invoke = invoke;
        this.parameters = parameters;
        this.locations = locations;
        GeneratedTypes = generatedTypes;
        MaximumNestedDepth = maximumNestedDepth;
    }

    internal IReadOnlyDictionary<string, Type> GeneratedTypes { get; }
    internal int MaximumNestedDepth { get; }

    internal static ClrClassRoutine Create(MethodInfo entry, IReadOnlyDictionary<string, Type> generatedTypes,
        SourceSpan[] locations, int maximumNestedDepth)
    {
        Type[] parameters = entry.GetParameters().SkipLast(1).Select(parameter => parameter.ParameterType).ToArray();
        // VmValue is internal. This adapter lives in the core module and invokes
        // the ordinary typed CLR entry without boxing scalar arguments.
        var method = new DynamicMethod("GeoBasicClrClassEntry", typeof(VmValue),
            [typeof(ReadOnlySpan<VmValue>), typeof(ClrClassFaultContext)], typeof(ClrClassRoutine).Module,
            skipVisibility: true);
        var il = method.GetILGenerator();
        var getItem = typeof(ReadOnlySpan<VmValue>).GetProperty("Item")!.GetMethod!;
        for (int i = 0; i < parameters.Length; i++)
        {
            il.Emit(OpCodes.Ldarga_S, (byte)0);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Call, getItem);
            if (parameters[i] == typeof(double))
                il.Emit(OpCodes.Call, typeof(ClrClassRoutine).GetMethod(nameof(ReadDouble), BindingFlags.Static | BindingFlags.NonPublic)!);
            else if (parameters[i] == typeof(string))
            {
                il.Emit(OpCodes.Call, typeof(VmValue).GetMethod(nameof(VmValue.ToObject))!);
                il.Emit(OpCodes.Castclass, typeof(string));
            }
            else
            {
                string property = parameters[i] == typeof(long) ? nameof(VmValue.IntegerValue) : nameof(VmValue.BooleanValue);
                il.Emit(OpCodes.Call, typeof(VmValue).GetProperty(property)!.GetMethod!);
            }
        }
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, entry);
        var resultType = entry.ReturnType;
        if (resultType == typeof(void))
        {
            var empty = il.DeclareLocal(typeof(VmValue));
            il.Emit(OpCodes.Ldloca, empty);
            il.Emit(OpCodes.Initobj, typeof(VmValue));
            il.Emit(OpCodes.Ldloc, empty);
        }
        else
        {
            string factory = resultType == typeof(long) ? nameof(VmValue.FromInteger) :
                resultType == typeof(bool) ? nameof(VmValue.FromBoolean) :
                resultType == typeof(double) ? nameof(VmValue.FromDouble) : nameof(VmValue.FromObject);
            il.Emit(OpCodes.Call, typeof(VmValue).GetMethod(factory)!);
        }
        il.Emit(OpCodes.Ret);
        return new ClrClassRoutine(method.CreateDelegate<EntryInvoker>(), parameters, locations, generatedTypes, maximumNestedDepth);
    }

    private static double ReadDouble(in VmValue value) => value.Kind == VmValueKind.Integer
        ? value.IntegerValue : value.DoubleValue;

    internal bool TryInvoke(ReadOnlySpan<VmValue> arguments, out VmValue result)
    {
        result = default;
        if (disabled || arguments.Length != parameters.Length)
            return false;
        for (int i = 0; i < arguments.Length; i++)
        {
            var argument = arguments[i];
            bool matches = parameters[i] == typeof(long) ? argument.Kind == VmValueKind.Integer :
                parameters[i] == typeof(bool) ? argument.Kind == VmValueKind.Boolean :
                parameters[i] == typeof(double) ? argument.Kind is VmValueKind.Integer or VmValueKind.Double :
                argument.Kind == VmValueKind.Reference && argument.ToObject() is string;
            if (!matches)
                return false;
        }

        var context = new ClrClassFaultContext(locations);
        try
        {
            result = invoke(arguments, context);
            return true;
        }
        catch (OverflowException) when (context.Location >= 0)
        {
            throw new BasicException(context.LookupSpan(), "Integer overflow.");
        }
        catch (DivideByZeroException) when (context.Location >= 0)
        {
            throw new BasicException(context.LookupSpan(), "Division by zero.");
        }
        catch (Exception error) when (context.Location < 0 && error is
            (InvalidProgramException or NotSupportedException or MemberAccessException or TypeLoadException))
        {
            // The emitted entry has not executed. After entry, propagate any failure;
            // a partially completed invocation must never be replayed.
            disabled = true;
            return false;
        }
    }
}
