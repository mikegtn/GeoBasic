namespace BasicLang.Core;

internal sealed class Cell
{
    private readonly string typeName;

    public Cell(string typeName, object? value)
    {
        this.typeName = typeName;
        Assign(value);
    }

    public object? Value { get; private set; }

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

        Value = value;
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
    private const int MaxLength = 1_000_000;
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

    public Cell ElementAt(long index, SourceSpan span)
    {
        if (index < 0 || index >= Length)
            throw new BasicException(span, $"Array index {index} is out of bounds for length {Length}.");
        return elements[(int)index];
    }
}

internal sealed record BasicEnum(string TypeName, string MemberName, long NumericValue);

internal static class RuntimeValues
{
    public static object? CopyValue(object? value) => value is BasicRecord record ? record.Copy() : value;

    public static object? ConvertValue(string typeName, object? value) =>
        typeName.Equals("Double", StringComparison.OrdinalIgnoreCase) && value is long number
            ? (object)(double)number
            : CopyValue(value);
}
