namespace GeoBasic.Core;

// Native collections retain typed cells so value records have the same copy and
// nested-field assignment semantics as array elements and ordinary variables.
internal sealed class BasicList(string elementType)
{
    private readonly List<Cell> elements = [];
    private readonly object gate = new();

    public string ElementType { get; } = elementType;
    public string TypeName => GenericTypeNames.Format("List", [ElementType]);
    public int Count { get { lock (gate) return elements.Count; } }
    public IEnumerable<object?> Values { get { lock (gate) return elements.Select(cell => cell.Value).ToArray(); } }

    public Cell ElementAt(long index, SourceSpan span)
    {
        lock (gate)
        {
            int position = CheckIndex(index, allowEnd: false, span);
            return elements[position];
        }
    }

    public object? Invoke(string name, object?[] arguments, SourceSpan span)
    {
        lock (gate)
            return InvokeLocked(name, arguments, span);
    }

    private object? InvokeLocked(string name, object?[] arguments, SourceSpan span)
    {
        switch (name.ToUpperInvariant())
        {
            case "ADD":
            case "APPEND":
                CheckCapacity(span);
                elements.Add(new Cell(ElementType, arguments[0]));
                return null;
            case "INSERT":
                int position = CheckIndex((long)arguments[0]!, allowEnd: true, span);
                CheckCapacity(span);
                elements.Insert(position, new Cell(ElementType, arguments[1]));
                return null;
            case "REMOVEAT":
                elements.RemoveAt(CheckIndex((long)arguments[0]!, allowEnd: false, span));
                return null;
            case "REMOVE":
                int match = IndexOf(arguments[0]);
                if (match < 0) return false;
                elements.RemoveAt(match);
                return true;
            case "CONTAINS":
                return IndexOf(arguments[0]) >= 0;
            case "INDEXOF":
                return (long)IndexOf(arguments[0]);
            case "CLEAR":
                elements.Clear();
                return null;
            case "TOARRAY":
                return BasicArray.FromValues(ElementType, elements.Select(cell => cell.Value).ToArray(), span);
            default:
                throw new InvalidOperationException($"Unresolved list method '{name}'.");
        }
    }

    private int CheckIndex(long index, bool allowEnd, SourceSpan span)
    {
        if (index < 0 || index > elements.Count || (!allowEnd && index == elements.Count))
            throw new BasicException(span, $"List index {index} is out of bounds for count {elements.Count}.");
        return (int)index;
    }

    private int IndexOf(object? value)
    {
        var converted = RuntimeValues.ConvertValue(ElementType, value);
        return elements.FindIndex(cell => RuntimeValues.AreEqual(cell.Value, converted));
    }

    private void CheckCapacity(SourceSpan span)
    {
        if (Count == BasicArray.MaxLength)
            throw new BasicException(span, $"List count cannot exceed {BasicArray.MaxLength}.");
    }
}

/// <summary>A read-only snapshot of the key and value of a dictionary entry.</summary>
internal sealed class BasicKeyValuePair(string keyType, string valueType, object key, object? value)
{
    public string KeyType { get; } = keyType;
    public string ValueType { get; } = valueType;
    public string TypeName => GenericTypeNames.Format("KeyValuePair", [KeyType, ValueType]);
    private readonly object? keySnapshot = RuntimeValues.CopyValue(key);
    private readonly object? valueSnapshot = RuntimeValues.CopyValue(value);

    public object? Key => RuntimeValues.CopyValue(keySnapshot);
    public object? Value => RuntimeValues.CopyValue(valueSnapshot);

    public object? ReadMember(string name) => name.ToUpperInvariant() switch
    {
        "KEY" => Key,
        "VALUE" => Value,
        _ => throw new InvalidOperationException($"Unresolved pair member '{name}'.")
    };
}

internal sealed class BasicDictionary(string keyType, string valueType)
{
    // Maintain order across removal and reinsertion. Keys() and Values() use
    // identical insertion order, and debugger paging displays matching entries.
    private readonly LinkedList<KeyValuePair<object, Cell>> entries = new();
    private readonly Dictionary<object, LinkedListNode<KeyValuePair<object, Cell>>> byKey = [];
    private readonly object gate = new();

    public string KeyType { get; } = keyType;
    public string ValueType { get; } = valueType;
    public string TypeName => GenericTypeNames.Format("Dictionary", [KeyType, ValueType]);
    public int Count { get { lock (gate) return byKey.Count; } }
    public IEnumerable<KeyValuePair<object, Cell>> Entries { get { lock (gate) return entries.ToArray(); } }

    public object Key(object? value, SourceSpan span)
    {
        var converted = RuntimeValues.ConvertValue(KeyType, value);
        if (converted is null || converted is double number && double.IsNaN(number))
            throw new BasicException(span, "Invalid dictionary key.");
        return converted;
    }

    public Cell ElementAt(object? key, SourceSpan span)
    {
        var converted = Key(key, span);
        lock (gate)
        {
            if (!byKey.TryGetValue(converted, out var node))
                throw new BasicException(span, "Dictionary key was not found.");
            return node.Value.Value;
        }
    }

    // Used by an assignment after the right side has been evaluated. A failed
    // right side must not insert a new key or alter the existing value.
    public void Set(object key, object? value, SourceSpan span)
    {
        lock (gate)
        {
            if (byKey.TryGetValue(key, out var node))
                node.Value.Value.Assign(value);
            else
                Add(key, value, span);
        }
    }

    private void Add(object key, object? value, SourceSpan span)
    {
        if (byKey.ContainsKey(key))
            throw new BasicException(span, "Dictionary already contains this key.");
        if (Count == BasicArray.MaxLength)
            throw new BasicException(span, $"Dictionary count cannot exceed {BasicArray.MaxLength}.");
        var entry = new KeyValuePair<object, Cell>(key, new Cell(ValueType, value));
        byKey.Add(key, entries.AddLast(entry));
    }

    public object? Invoke(string name, object?[] arguments, SourceSpan span)
    {
        lock (gate)
            return InvokeLocked(name, arguments, span);
    }

    private object? InvokeLocked(string name, object?[] arguments, SourceSpan span)
    {
        switch (name.ToUpperInvariant())
        {
            case "ADD":
                Add(Key(arguments[0], span), arguments[1], span);
                return null;
            case "CONTAINSKEY":
                return byKey.ContainsKey(Key(arguments[0], span));
            case "REMOVE":
                if (!byKey.Remove(Key(arguments[0], span), out var removed)) return false;
                entries.Remove(removed);
                return true;
            case "CLEAR":
                byKey.Clear();
                entries.Clear();
                return null;
            case "KEYS":
                return BasicArray.FromValues(KeyType, entries.Select(entry => entry.Key).ToArray(), span);
            case "VALUES":
                return BasicArray.FromValues(ValueType, entries.Select(entry => entry.Value.Value).ToArray(), span);
            default:
                throw new InvalidOperationException($"Unresolved dictionary method '{name}'.");
        }
    }
}
