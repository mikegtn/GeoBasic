using ObjectInstance = GeoBasic.Core.Interpreter.ObjectInstance;

namespace GeoBasic.Core;

internal sealed class Cell
{
    private readonly string typeName;
    private readonly VmValueKind storageKind;
    private enum ReferenceArrayKind { None, String, Object, Field }
    private readonly ReferenceArrayKind referenceArrayKind;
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

    internal Cell(string typeName, VmValueKind storageKind, long[] backing, int index)
    {
        this.typeName = typeName;
        this.storageKind = storageKind;
        primitiveBits = index;
        value = backing;
    }

    internal Cell(string typeName, string[] backing, int index)
    {
        this.typeName = typeName;
        storageKind = VmValueKind.Reference;
        referenceArrayKind = ReferenceArrayKind.String;
        primitiveBits = index;
        value = backing;
    }

    internal Cell(string typeName, ObjectInstance?[] backing, int index)
    {
        this.typeName = typeName;
        storageKind = VmValueKind.Reference;
        referenceArrayKind = ReferenceArrayKind.Object;
        primitiveBits = index;
        value = backing;
    }

    // A captured object field is a stable cell over the object's own storage.
    internal static Cell ForField(string typeName, object?[] backing, int index) =>
        new(typeName, backing, index);

    private Cell(string typeName, object?[] backing, int index)
    {
        this.typeName = typeName;
        storageKind = VmValueKind.Reference;
        referenceArrayKind = ReferenceArrayKind.Field;
        primitiveBits = index;
        value = backing;
    }

    // A compact array element is a stable cell whose scalar bits live in the
    // backing array. Ordinary scalar cells keep their bits in the cell itself.
    private ref long PrimitiveValueRef()
    {
        if (value is long[] backing)
            return ref backing[(int)primitiveBits];
        return ref primitiveBits;
    }

    public object? Value => storageKind == VmValueKind.Reference
        ? ReadReference()
        : ReadVmValue(copy: false).ToObject();

    private object? ReadReference() => referenceArrayKind switch
    {
        ReferenceArrayKind.String => Volatile.Read(ref ((string[])value!)[(int)primitiveBits]),
        ReferenceArrayKind.Object => Volatile.Read(ref ((ObjectInstance?[])value!)[(int)primitiveBits]),
        ReferenceArrayKind.Field => Volatile.Read(ref ((object?[])value!)[(int)primitiveBits]),
        _ => Volatile.Read(ref value)
    };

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
            return VmValue.FromPrimitiveBits(storageKind, Volatile.Read(ref PrimitiveValueRef()));

        var snapshot = VmValue.FromObject(ReadReference());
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

        Volatile.Write(ref PrimitiveValueRef(), value.PrimitiveBits);
    }

    private void AssignReferenceSnapshot(object? value)
    {
        if (referenceArrayKind == ReferenceArrayKind.String)
        {
            Volatile.Write(ref ((string[])this.value!)[(int)primitiveBits], (string)value!);
            return;
        }
        if (referenceArrayKind == ReferenceArrayKind.Object)
        {
            Volatile.Write(ref ((ObjectInstance?[])this.value!)[(int)primitiveBits], (ObjectInstance?)value);
            return;
        }
        if (referenceArrayKind == ReferenceArrayKind.Field)
            StoreReference(ref ((object?[])this.value!)[(int)primitiveBits], value);
        else
            StoreReference(ref this.value, value);
    }

    // Apply the storage conversion and record semantics of an ordinary cell to
    // a reference slot embedded in its owner.
    internal static void AssignReference(ref object? storage, string typeName, VmValue value) =>
        StoreReference(ref storage, RuntimeValues.ConvertValue(typeName, value.ToObject()));

    private static void StoreReference(ref object? storage, object? value)
    {
        // A record occupies the same storage when assigned a new value. Keep its field
        // cells addressable even when assignment happens during evaluation of another target.
        if (value is BasicRecord incoming && Volatile.Read(ref storage) is BasicRecord current &&
            current.TypeName.Equals(incoming.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (name, field) in current.Fields)
                field.AssignVmSnapshot(incoming.Fields[name].ReadVmValue(copy: false));
            return;
        }

        Volatile.Write(ref storage, value);
    }

    // The original record graph is captured separately. Reattaching that exact
    // reference avoids the normal assignment path's record value-copy semantics.
    internal void RestoreTransactionValue(VmValue snapshot)
    {
        if (storageKind == VmValueKind.Reference && referenceArrayKind == ReferenceArrayKind.None)
            Volatile.Write(ref value, snapshot.ToObject());
        else if (referenceArrayKind == ReferenceArrayKind.Field)
            Volatile.Write(ref ((object?[])value!)[(int)primitiveBits], snapshot.ToObject());
        else
            AssignVmSnapshot(snapshot);
    }

    public Cell Copy() => storageKind == VmValueKind.Reference
        ? new Cell(typeName, Value)
        : new Cell(typeName, ReadVmValue(copy: false));

    // Only adopt a freshly created, unexposed record. Subsequent reads and
    // assignments use the normal record value-copy and stable-address paths.
    internal static Cell FromOwnedRecord(string typeName, BasicRecord record) =>
        new Cell(typeName, (object?)null) { value = record };
}

internal sealed class BasicRecord(string typeName, int capacity = 0)
{
    public string TypeName { get; } = typeName;
    public Dictionary<string, Cell> Fields { get; } = new(capacity, StringComparer.OrdinalIgnoreCase);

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
    private readonly Cell[]? elements;
    private readonly long[]? primitiveElements;
    private readonly string[]? stringElements;
    private readonly ObjectInstance?[]? objectElements;
    private readonly VmValueKind primitiveKind;
    private Cell?[]? elementAddresses;

    public string ElementType { get; }
    public long Length => primitiveElements?.LongLength ?? stringElements?.LongLength ?? objectElements?.LongLength ?? elements!.LongLength;

    public BasicArray(string elementType, long length, Func<string, object?> defaultValue, SourceSpan span,
        bool useVmStorage = false)
    {
        ElementType = elementType;
        int count = CheckedLength(length, span);
        var kind = useVmStorage ? PrimitiveKind(elementType) : VmValueKind.Reference;
        if (kind != VmValueKind.Reference)
        {
            var bits = new long[count];
            for (int i = 0; i < count; i++)
            {
                var initial = WidenDouble(kind, VmValue.FromObject(defaultValue(elementType)));
                if (initial.Kind != kind)
                {
                    // Preserve the callback's values and evaluation order even when
                    // it supplies a value unsuitable for the compact representation.
                    // Reconstruct the earlier cells with their already-evaluated values.
                    elements = new Cell[count];
                    for (int previous = 0; previous < i; previous++)
                        elements[previous] = new Cell(elementType, VmValue.FromPrimitiveBits(kind, bits[previous]));
                    elements[i] = new Cell(elementType, initial);
                    for (int remaining = i + 1; remaining < count; remaining++)
                        elements[remaining] = new Cell(elementType, VmValue.FromObject(defaultValue(elementType)));
                    return;
                }
                bits[i] = initial.PrimitiveBits;
            }

            primitiveKind = kind;
            primitiveElements = bits;
            return;
        }

        elements = new Cell[count];
        for (int i = 0; i < count; i++)
        {
            var initial = defaultValue(elementType);
            elements[i] = useVmStorage
                ? new Cell(elementType, VmValue.FromObject(initial))
                : new Cell(elementType, initial);
        }
    }

    private BasicArray(string elementType, int length, VmValueKind kind)
    {
        ElementType = elementType;
        primitiveKind = kind;
        primitiveElements = new long[length];
    }

    private BasicArray(string[] ownedElements)
    {
        ElementType = "String";
        stringElements = ownedElements;
    }

    private BasicArray(string elementType, int length)
    {
        ElementType = elementType;
        objectElements = new ObjectInstance?[length];
    }

    private BasicArray(string elementType, Cell[] ownedElements)
    {
        ElementType = elementType;
        elements = ownedElements;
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

    // The VM's normal BASIC defaults for these three types are all represented by
    // zero bits, so no element initialization callback or individual cell is needed.
    internal static BasicArray CreateDefaultVmArray(string elementType, long length,
        Func<string, object?> defaultValue, SourceSpan span)
    {
        var kind = PrimitiveKind(elementType);
        if (elementType.Equals("String", StringComparison.OrdinalIgnoreCase))
        {
            var strings = new string[CheckedLength(length, span)];
            Array.Fill(strings, string.Empty);
            return new BasicArray(strings);
        }
        return kind != VmValueKind.Reference
            ? new BasicArray(elementType, CheckedLength(length, span), kind)
            : new BasicArray(elementType, length, defaultValue, span, useVmStorage: true);
    }

    internal static BasicArray CreatePrimitiveDefaultArray(string elementType, long length, SourceSpan span)
    {
        var kind = PrimitiveKind(elementType);
        if (kind == VmValueKind.Reference)
            throw new InvalidOperationException($"Unsupported native array element type '{elementType}'.");
        return new BasicArray(elementType, CheckedLength(length, span), kind);
    }

    // Class and interface elements have reference identity and a Nothing default.
    // The caller resolves and verifies the element type before selecting storage.
    internal static BasicArray CreateObjectDefaultArray(string elementType, long length, SourceSpan span) =>
        new(elementType, CheckedLength(length, span));

    public static BasicArray FromValues(string elementType, IReadOnlyList<object?> values, SourceSpan span) =>
        new(elementType, values, span);

    // Database projection creates new records that have not escaped. Adopting
    // these records avoids an unnecessary deep record copy at publication.
    internal static BasicArray FromOwnedRecords(string elementType, IReadOnlyList<object?> values, SourceSpan span)
    {
        var cells = new Cell[CheckedLength(values.Count, span)];
        for (int i = 0; i < cells.Length; i++)
        {
            if (values[i] is not BasicRecord record || !record.TypeName.Equals(elementType, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("An owned record array requires records of its declared element type.");
            cells[i] = Cell.FromOwnedRecord(elementType, record);
        }
        return new BasicArray(elementType, cells);
    }

    // Split returns fresh storage that has no aliases outside the language array.
    internal static BasicArray FromOwnedStrings(string[] ownedElements, SourceSpan span)
    {
        CheckedLength(ownedElements.LongLength, span);
        return new BasicArray(ownedElements);
    }

    public IEnumerable<object?> Values => primitiveElements is not null ? PrimitiveValues()
        : stringElements is not null ? StringValues()
        : objectElements is not null ? ObjectValues() : elements!.Select(cell => cell.Value);

    private IEnumerable<ObjectInstance?> ObjectValues()
    {
        var objects = objectElements!;
        for (int i = 0; i < objects.Length; i++)
            yield return Volatile.Read(ref objects[i]);
    }

    internal IEnumerable<string> StringValues()
    {
        if (stringElements is { } strings)
        {
            for (int i = 0; i < strings.Length; i++)
                yield return Volatile.Read(ref strings[i]);
        }
        else
            foreach (var cell in elements!)
                yield return (string)cell.Value!;
    }

    private IEnumerable<object?> PrimitiveValues()
    {
        var bits = primitiveElements!;
        for (int i = 0; i < bits.Length; i++)
            yield return VmValue.FromPrimitiveBits(primitiveKind, Volatile.Read(ref bits[i])).ToObject();
    }

    internal int CheckIndex(long index, SourceSpan span)
    {
        long length = Length;
        if (index < 0 || index >= length)
            throw new BasicException(span, $"Array index {index} is out of bounds for length {length}.");
        return (int)index;
    }

    public Cell ElementAt(long index, SourceSpan span)
    {
        int position = CheckIndex(index, span);
        if (primitiveElements is null && stringElements is null && objectElements is null)
            return elements![position];

        // Addresses are needed by legacy callers that retain a Cell. Allocate and
        // publish these wrappers only on demand, with one shared identity per index.
        var cache = Volatile.Read(ref elementAddresses);
        if (cache is null)
        {
            var created = new Cell?[primitiveElements?.Length ?? stringElements?.Length ?? objectElements!.Length];
            cache = Interlocked.CompareExchange(ref elementAddresses, created, null) ?? created;
        }

        var address = Volatile.Read(ref cache[position]);
        if (address is not null)
            return address;

        var wrapper = primitiveElements is { } bits
            ? new Cell(ElementType, primitiveKind, bits, position)
            : stringElements is { } strings ? new Cell(ElementType, strings, position)
            : new Cell(ElementType, objectElements!, position);
        return Interlocked.CompareExchange(ref cache[position], wrapper, null) ?? wrapper;
    }

    // The direct accessors take a previously checked index. In particular, callers
    // evaluating an assignment should check the address before the right-hand side.
    internal VmValue ReadVmValueAt(int index, bool copy = true) => primitiveElements is { } bits
        ? VmValue.FromPrimitiveBits(primitiveKind, Volatile.Read(ref bits[index]))
        : stringElements is { } strings ? VmValue.FromObject(Volatile.Read(ref strings[index]))
        : objectElements is { } objects ? VmValue.FromObject(Volatile.Read(ref objects[index]))
        : elements![index].ReadVmValue(copy);

    internal void AssignVmValueAt(int index, VmValue value)
    {
        if (primitiveElements is not { } bits)
        {
            if (stringElements is { } strings)
                Volatile.Write(ref strings[index], (string)value.ToObject()!);
            else if (objectElements is { } objects)
                Volatile.Write(ref objects[index], (ObjectInstance?)value.ToObject());
            else
                elements![index].AssignVmValue(value);
            return;
        }

        value = WidenDouble(primitiveKind, value);
        if (value.Kind != primitiveKind)
            throw new InvalidOperationException($"Invalid value for {ElementType} storage.");
        Volatile.Write(ref bits[index], value.PrimitiveBits);
    }

    internal long ReadIntegerAt(int index) => primitiveElements is { } bits
        ? Volatile.Read(ref bits[index])
        : elements![index].ReadVmValue(copy: false).IntegerValue;

    internal bool ReadBooleanAt(int index) => primitiveElements is { } bits
        ? Volatile.Read(ref bits[index]) != 0
        : elements![index].ReadVmValue(copy: false).BooleanValue;

    internal double ReadDoubleAt(int index) => primitiveElements is { } bits
        ? BitConverter.Int64BitsToDouble(Volatile.Read(ref bits[index]))
        : elements![index].ReadVmValue(copy: false).DoubleValue;

    internal ObjectInstance? ReadObjectAt(int index) => objectElements is { } objects
        ? Volatile.Read(ref objects[index])
        : (ObjectInstance?)elements![index].Value;

    internal void WriteObjectAt(int index, ObjectInstance? value)
    {
        if (objectElements is { } objects)
            Volatile.Write(ref objects[index], value);
        else
            elements![index].Assign(value);
    }

    internal void WriteIntegerAt(int index, long value)
    {
        if (primitiveKind == VmValueKind.Integer)
            Volatile.Write(ref primitiveElements![index], value);
        else
            AssignVmValueAt(index, VmValue.FromInteger(value));
    }

    internal void WriteBooleanAt(int index, bool value)
    {
        if (primitiveKind == VmValueKind.Boolean)
            Volatile.Write(ref primitiveElements![index], value ? 1L : 0L);
        else
            AssignVmValueAt(index, VmValue.FromBoolean(value));
    }

    internal void WriteDoubleAt(int index, double value)
    {
        if (primitiveKind == VmValueKind.Double)
            Volatile.Write(ref primitiveElements![index], BitConverter.DoubleToInt64Bits(value));
        else
            AssignVmValueAt(index, VmValue.FromDouble(value));
    }

    internal void CaptureTransactionState(TransactionSnapshot snapshot)
    {
        if (primitiveElements is { } bits)
            snapshot.CaptureArray(bits);
        else if (stringElements is { } strings)
            snapshot.CaptureArray(strings);
        else if (objectElements is { } objects)
            foreach (var item in snapshot.CaptureArray(objects))
                snapshot.Visit(item);
        else
            foreach (var cell in elements!)
                snapshot.Visit(cell);
    }

    private static int CheckedLength(long length, SourceSpan span)
    {
        if (length < 0 || length > MaxLength)
            throw new BasicException(span, $"Array length must be between 0 and {MaxLength}.");
        return (int)length;
    }

    private static VmValueKind PrimitiveKind(string elementType)
    {
        if (elementType.Equals("Integer", StringComparison.OrdinalIgnoreCase))
            return VmValueKind.Integer;
        if (elementType.Equals("Boolean", StringComparison.OrdinalIgnoreCase))
            return VmValueKind.Boolean;
        if (elementType.Equals("Double", StringComparison.OrdinalIgnoreCase))
            return VmValueKind.Double;
        return VmValueKind.Reference;
    }

    private static VmValue WidenDouble(VmValueKind target, VmValue value) =>
        target == VmValueKind.Double && value.Kind == VmValueKind.Integer
            ? VmValue.FromDouble(value.IntegerValue)
            : value;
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
        if (left is decimal a && right is long b) return a == b;
        if (left is long c && right is decimal d) return c == d;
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
        value is long integer && DecimalSupport.IsDecimal(typeName) ? (object)(decimal)integer :
        typeName.Equals("Double", StringComparison.OrdinalIgnoreCase) && value is long number
            ? (object)(double)number
            : CopyValue(value);
}
