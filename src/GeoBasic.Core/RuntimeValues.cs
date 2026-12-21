namespace GeoBasic.Core;

internal sealed class Cell
{
    private readonly string typeName;
    private object? value;

    public Cell(string typeName, object? value)
    {
        this.typeName = typeName;
        Assign(value);
    }

    public object? Value => Volatile.Read(ref value);
    public string TypeName => typeName;

    public void Assign(object? value) => AssignSnapshot(RuntimeValues.ConvertValue(typeName, value));

    private void AssignSnapshot(object? value)
    {
        // A record occupies the same storage when assigned a new value. Keep its field
        // cells addressable even when assignment happens during evaluation of another target.
        if (Value is BasicRecord current && value is BasicRecord incoming &&
            current.TypeName.Equals(incoming.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var (name, field) in current.Fields)
                field.AssignSnapshot(incoming.Fields[name].Value);
            return;
        }

        Volatile.Write(ref this.value, value);
    }

    public Cell Copy() => new(typeName, Value);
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

    public BasicArray(string elementType, long length, Func<string, object?> defaultValue, SourceSpan span)
    {
        if (length < 0 || length > MaxLength)
            throw new BasicException(span, $"Array length must be between 0 and {MaxLength}.");

        ElementType = elementType;
        elements = new Cell[(int)length];
        for (int i = 0; i < elements.Length; i++)
            elements[i] = new Cell(elementType, defaultValue(elementType));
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
