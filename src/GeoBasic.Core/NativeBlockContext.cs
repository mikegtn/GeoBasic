namespace GeoBasic.Core;

/// <summary>A reference to a cell in the native block's surrounding lexical scope.</summary>
internal sealed record NativeBinding(string Name, string TypeName);

/// <summary>A bounds-checked array address captured before evaluating an assignment's value.</summary>
internal readonly record struct NativeArrayAddress(BasicArray Array, int Index);

internal sealed record NativeCallSignature(string Name, string[] Parameters, string ReturnType)
{
    internal SourceSpan CallSpan { get; init; }
    internal RoutineDecl? Leaf { get; init; }
}

/// <summary>
/// A verified primitive leaf and its canonical execution path. Direct invocation
/// is safe because the leaf has no externally observable side effects.
/// </summary>
internal sealed class NativeCallSite(PrimitiveRoutine primitive, Func<VmValue[], VmValue> fallback)
{
    private VmValue[] argumentBuffer = [];

    // Each syntactic call site owns its buffer. Nested argument calls use their
    // own sites, and the eligible primitive callees cannot re-enter the block.
    internal VmValue[] ArgumentSpace(int count)
    {
        if (argumentBuffer.Length != count)
            argumentBuffer = new VmValue[count];
        return argumentBuffer;
    }

    internal VmValue Invoke(VmValue[] arguments) =>
        primitive.TryInvoke(arguments, out var result) ? result : fallback(arguments);

    internal bool InvokeIntegerPredicate(long argument)
    {
        if (primitive.DirectInvoker is Func<long, bool> invoke)
        {
            try
            {
                return invoke(argument);
            }
            catch (Exception error) when (error is OverflowException or DivideByZeroException)
            {
                // Replay the pure leaf to recover its precise BASIC diagnostic.
            }
            catch (Exception error) when (error is InvalidProgramException or NotSupportedException or MethodAccessException)
            {
                primitive.Disable();
            }
        }

        return fallback([VmValue.FromInteger(argument)]).BooleanValue;
    }

    internal long InvokeIntegerUnary(long argument)
    {
        if (primitive.DirectInvoker is Func<long, long> invoke)
        {
            try
            {
                return invoke(argument);
            }
            catch (Exception error) when (error is OverflowException or DivideByZeroException)
            {
                // Replay the pure leaf to recover its precise BASIC diagnostic.
            }
            catch (Exception error) when (error is InvalidProgramException or NotSupportedException or MethodAccessException)
            {
                primitive.Disable();
            }
        }

        return fallback([VmValue.FromInteger(argument)]).IntegerValue;
    }
}

/// <summary>
/// Runtime services and live external storage for an accelerated, verified block.
/// Cells and arrays retain their ordinary language identity and storage semantics.
/// </summary>
internal sealed partial class NativeBlockContext(
    Cell[] bindings, NativeCallSite[] calls, IReadOnlyList<SourceSpan> locations)
{
    public bool Entered { get; set; }
    public int FaultLocation { get; set; } = -1;

    private Cell GetBinding(int index) => bindings[index];
    private SourceSpan GetLocation(int index) => locations[index];

    public long ReadInteger(int binding) => ReadIntegerElement(bindings[binding]);
    public bool ReadBoolean(int binding) => ReadBooleanElement(bindings[binding]);
    public double ReadDouble(int binding) => ReadDoubleElement(bindings[binding]);
    public string ReadString(int binding) => (string)bindings[binding].Value!;
    public BasicArray? ReadArray(int binding) => (BasicArray?)bindings[binding].Value;

    public void WriteInteger(int binding, long value) => WriteIntegerElement(bindings[binding], value);
    public void WriteBoolean(int binding, bool value) => WriteBooleanElement(bindings[binding], value);
    public void WriteDouble(int binding, double value) => WriteDoubleElement(bindings[binding], value);
    public void WriteString(int binding, string value) => bindings[binding].Assign(value);
    public void WriteArray(int binding, BasicArray? value) => bindings[binding].Assign(value);

    public BasicArray NewArray(string elementType, long length, int spanIndex) =>
        elementType == "String"
            ? BasicArray.CreateDefaultVmArray(elementType, length, _ => string.Empty, locations[spanIndex])
            : BasicArray.CreatePrimitiveDefaultArray(elementType, length, locations[spanIndex]);

    public BasicArray RequireArray(BasicArray? array, int receiverSpan) =>
        array ?? throw new BasicException(locations[receiverSpan], "Cannot index Nothing.");

    public long ArrayLength(BasicArray? array, int receiverSpan) =>
        array?.Length ?? throw new BasicException(locations[receiverSpan], "Cannot access a member of Nothing.");

    public NativeArrayAddress ArrayAddress(BasicArray array, long index, int spanIndex) =>
        new(array, array.CheckIndex(index, locations[spanIndex]));

    public static long ReadIntegerArrayElement(NativeArrayAddress address) => address.Array.ReadIntegerAt(address.Index);
    public static bool ReadBooleanArrayElement(NativeArrayAddress address) => address.Array.ReadBooleanAt(address.Index);
    public static double ReadDoubleArrayElement(NativeArrayAddress address) => address.Array.ReadDoubleAt(address.Index);
    public static string ReadStringArrayElement(NativeArrayAddress address) => (string)address.Array.ReadVmValueAt(address.Index).ToObject()!;

    public static void WriteIntegerArrayElement(NativeArrayAddress address, long value) => address.Array.WriteIntegerAt(address.Index, value);
    public static void WriteBooleanArrayElement(NativeArrayAddress address, bool value) => address.Array.WriteBooleanAt(address.Index, value);
    public static void WriteDoubleArrayElement(NativeArrayAddress address, double value) => address.Array.WriteDoubleAt(address.Index, value);
    public static void WriteStringArrayElement(NativeArrayAddress address, string value) => address.Array.AssignVmValueAt(address.Index, VmValue.FromObject(value));

    public static long ReadIntegerElement(Cell cell) => cell.ReadVmValue(copy: false).IntegerValue;
    public static bool ReadBooleanElement(Cell cell) => cell.ReadVmValue(copy: false).BooleanValue;
    public static double ReadDoubleElement(Cell cell) => cell.ReadVmValue(copy: false).DoubleValue;

    public static void WriteIntegerElement(Cell cell, long value) => cell.AssignVmValue(VmValue.FromInteger(value));
    public static void WriteBooleanElement(Cell cell, bool value) => cell.AssignVmValue(VmValue.FromBoolean(value));
    public static void WriteDoubleElement(Cell cell, double value) => cell.AssignVmValue(VmValue.FromDouble(value));

    public bool CallIntegerPredicate(int callSite, long argument) => calls[callSite].InvokeIntegerPredicate(argument);
    public long CallIntegerUnary(int callSite, long argument) => calls[callSite].InvokeIntegerUnary(argument);
    public VmValue[] ArgumentSpace(int callSite, int count) => calls[callSite].ArgumentSpace(count);
    public VmValue Call(int callSite, VmValue[] arguments) => calls[callSite].Invoke(arguments);
}
