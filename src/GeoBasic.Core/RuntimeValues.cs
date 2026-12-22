namespace GeoBasic.Core;

internal sealed class Cell
{
    private readonly string typeName;
    private readonly VmValueKind storageKind;
    private long primitiveBits;
    private object? value;

    // AST and object-library callers already operate on boxed values. Preserve
    // their reference-backed storage and let bytecode locals opt into scalar cells.
    public Cell(string typeName, object? value)
    {
        this.typeName = typeName;
        storageKind = VmValueKind.Reference;
        Assign(value);
    }

    internal Cell(string typeName, VmValue value)
    {
        this.typeName = typeName;
        // A nullable Integer needs a separate reference representation to distinguish Nothing
        // from every possible Int64 value in one atomic read or write.
        if (typeName.Equals("Integer", StringComparison.OrdinalIgnoreCase) && value.Kind == VmValueKind.Integer)
            storageKind = VmValueKind.Integer;
        else if (typeName.Equals("Boolean", StringComparison.OrdinalIgnoreCase) && value.Kind == VmValueKind.Boolean)
            storageKind = VmValueKind.Boolean;
        else if (typeName.Equals("Double", StringComparison.OrdinalIgnoreCase) &&
            value.Kind is VmValueKind.Integer or VmValueKind.Double)
            storageKind = VmValueKind.Double;
        else
            storageKind = VmValueKind.Reference;

        AssignVmValue(value);
    }

    public object? Value => storageKind == VmValueKind.Reference
        ? Volatile.Read(ref value)
        : ReadVmValue(copy: false).ToObject();

    public string TypeName => typeName;

    public void Assign(object? value)
    {
        if (storageKind == VmValueKind.Reference)
            AssignReferenceSnapshot(RuntimeValues.ConvertValue(typeName, value));
        else
            AssignVmValue(VmValue.FromObject(value));
    }

    internal VmValue ReadVmValue(bool copy = true)
    {
        if (storageKind != VmValueKind.Reference)
            return VmValue.FromPrimitiveBits(storageKind, Volatile.Read(ref primitiveBits));

        var snapshot = VmValue.FromObject(Volatile.Read(ref value));
        return copy ? snapshot.Copy() : snapshot;
    }

    internal void AssignVmValue(VmValue value)
    {
        if (storageKind == VmValueKind.Reference)
        {
            AssignReferenceSnapshot(RuntimeValues.ConvertValue(typeName, value.ToObject()));
            return;
        }

        if (storageKind == VmValueKind.Double && value.Kind == VmValueKind.Integer)
            value = VmValue.FromDouble(value.IntegerValue);

        AssignVmSnapshot(value);
    }

    private void AssignVmSnapshot(VmValue value)
    {
        if (storageKind == VmValueKind.Reference)
        {
            AssignReferenceSnapshot(value.ToObject());
            return;
        }

        if (storageKind != value.Kind)
            throw new InvalidOperationException($"Invalid value for {typeName} storage.");

        Volatile.Write(ref primitiveBits, value.PrimitiveBits);
    }

    private void AssignReferenceSnapshot(object? value)
    {
        // A record occupies the same storage when assigned a new value. Keep its field
        // cells addressable even when assignment happens during evaluation of another target.
        if (Volatile.Read(ref this.value) is BasicRecord current && value is BasicRecord incoming &&
            current.TypeName.Equals(incoming.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (name, field) in current.Fields)
                field.AssignVmSnapshot(incoming.Fields[name].ReadVmValue(copy: false));
            return;
        }

        Volatile.Write(ref this.value, value);
    }

    public Cell Copy() => storageKind == VmValueKind.Reference
        ? new Cell(typeName, Value)
        : new Cell(typeName, ReadVmValue(copy: false));
}

internal sealed class BasicRecord(string typeName)
{
    public string TypeName { get; } = typeName;
    public Dictionary<string, Cell> Fields { get; } = new(StringComparer.OrdinalIgnoreCase);

    public BasicRecord Copy()
    {
        var copy = new BasicRecord(TypeName);
        foreach (var (name, field) in Fields)
            copy.Fields.Add(name, field.Copy());
        return copy;
    }
}

internal sealed class BasicArray
{
    internal const int MaxLength = 1_000_000;
    private readonly Cell[] elements;

    public string ElementType { get; }
    public long Length => elements.LongLength;

    public BasicArray(string elementType, long length, Func<string, object?> defaultValue, SourceSpan span,
        bool useVmStorage = false)
    {
        if (length < 0 || length > MaxLength)
            throw new BasicException(span, $"Array length must be between 0 and {MaxLength}.");

        ElementType = elementType;
        elements = new Cell[(int)length];
        for (int i = 0; i < elements.Length; i++)
        {
            var initial = defaultValue(elementType);
            elements[i] = useVmStorage
                ? new Cell(elementType, VmValue.FromObject(initial))
                : new Cell(elementType, initial);
        }
    }

    private BasicArray(string elementType, IReadOnlyList<object?> values, SourceSpan span)
    {
        if (values.Count > MaxLength)
            throw new BasicException(span, $"Array length must be between 0 and {MaxLength}.");
        ElementType = elementType;
        elements = new Cell[values.Count];
        for (int i = 0; i < elements.Length; i++)
            elements[i] = new Cell(elementType, values[i]);
    }

    public static BasicArray FromValues(string elementType, IReadOnlyList<object?> values, SourceSpan span) =>
        new(elementType, values, span);

    public IEnumerable<object?> Values => elements.Select(cell => cell.Value);

    public Cell ElementAt(long index, SourceSpan span)
    {
        if (index < 0 || index >= Length)
            throw new BasicException(span, $"Array index {index} is out of bounds for length {Length}.");
        return elements[(int)index];
    }
}

internal sealed record BasicEnum(string TypeName, string MemberName, long NumericValue);

// A language exception value is immutable and has reference identity.
internal sealed class BasicErrorValue(string message, SourceSpan origin = default)
{
    public string Message { get; } = message;
    public string Source { get; } = origin.SourceName ?? string.Empty;
    public long Line { get; } = origin.Line;
    public long Column { get; } = origin.Column;

    public object ReadMember(string name) => name.ToUpperInvariant() switch
    {
        "MESSAGE" => Message,
        "SOURCE" => Source,
        "LINE" => Line,
        "COLUMN" => Column,
        _ => throw new InvalidOperationException($"Unknown exception property '{name}'.")
    };
}

internal static class RuntimeValues
{
    public static bool AreEqual(object? left, object? right)
    {
        if (left is long leftInteger && right is long rightInteger)
            return leftInteger == rightInteger;
        if (left is long or double && right is long or double)
        {
            double leftNumber = left is long li ? li : (double)left;
            double rightNumber = right is long ri ? ri : (double)right;
            return leftNumber == rightNumber;
        }

        if (left is BasicRecord leftRecord && right is BasicRecord rightRecord)
        {
            if (!leftRecord.TypeName.Equals(rightRecord.TypeName, StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (var (name, field) in leftRecord.Fields)
            {
                if (!AreEqual(field.Value, rightRecord.Fields[name].Value))
                    return false;
            }
            return true;
        }
        return Equals(left, right);
    }

    public static object? CopyValue(object? value) => value is BasicRecord record ? record.Copy() : value;

    public static object? ConvertValue(string typeName, object? value) =>
        typeName.Equals("Double", StringComparison.OrdinalIgnoreCase) && value is long number
            ? (object)(double)number
            : CopyValue(value);
}
