using System.Runtime.InteropServices;

namespace GeoBasic.Core;

internal sealed class BasicList(string elementType)
{
    private readonly List<CollectionValue> elements = [];
    private readonly object gate = new();

    public string ElementType { get; } = elementType;
    public string TypeName => GenericTypeNames.Format("List", [ElementType]);
    public int Count { get { lock (gate) return elements.Count; } }
    public IEnumerable<object?> Values { get { lock (gate) return Snapshot(); } }

    internal void CaptureTransactionState(TransactionSnapshot snapshot)
    {
        lock (gate)
        {
            var original = elements.ToArray();
            snapshot.Remember(() =>
            {
                lock (gate)
                {
                    elements.Clear();
                    elements.AddRange(original);
                }
            });
            foreach (var entry in original)
                entry.CaptureTransactionReferences(snapshot);
        }
    }

    private object?[] Snapshot()
    {
        var snapshot = new object?[elements.Count];
        for (int i = 0; i < snapshot.Length; i++)
            snapshot[i] = elements[i].Read(copy: false).ToObject();
        return snapshot;
    }

    // Materialize an owned typed snapshot while the list's shape is locked.
    // Numeric readers can convert inline scalar values without boxing them.
    internal T[] CaptureValues<T>(Func<VmValue, T> convert, CancellationToken cancellation)
    {
        lock (gate)
        {
            var snapshot = new T[elements.Count];
            for (int i = 0; i < snapshot.Length; i++)
            {
                if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                snapshot[i] = convert(elements[i].Read(copy: false));
            }
            return snapshot;
        }
    }

    // A numeric aggregate needs only its exact total and cardinality. Read
    // under the same shape lock as CaptureValues, without an intermediate
    // boxed or typed array. Materialized element cells still supply the value.
    internal (Int128 Sum, int Count) SumIntegers(CancellationToken cancellation)
    {
        lock (gate)
        {
            var values = CollectionsMarshal.AsSpan(elements);
            Int128 total = 0;
            for (int i = 0; i < values.Length; i++)
            {
                if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                var value = values[i].Read(copy: false);
                total += value.Kind == VmValueKind.Integer ? value.IntegerValue : (long)value.ToObject()!;
            }
            return (total, values.Length);
        }
    }

    public Cell ElementAt(long index, SourceSpan span)
    {
        lock (gate)
        {
            int position = CheckIndex(index, allowEnd: false, span);
            return CollectionsMarshal.AsSpan(elements)[position].Address(ElementType);
        }
    }

    internal VmValue ReadVmValueAt(long index, SourceSpan span, bool copy = true)
    {
        lock (gate)
            return elements[CheckIndex(index, allowEnd: false, span)].Read(copy);
    }

    internal void AddInteger(long value, SourceSpan span) => Add(VmValue.FromInteger(value), span);
    internal long ReadInteger(long index, SourceSpan span) => ReadVmValueAt(index, span, copy: false).IntegerValue;

    private void Add(VmValue value, SourceSpan span)
    {
        lock (gate)
        {
            CheckCapacity(span);
            elements.Add(new CollectionValue(ElementType, value));
        }
    }

    public object? Invoke(string name, object?[] arguments, SourceSpan span) =>
        InvokeCore(CollectionMethods.Decode(name),
            arguments.Length > 0 ? VmValue.FromObject(arguments[0]) : default,
            arguments.Length > 1 ? VmValue.FromObject(arguments[1]) : default, span).ToObject();

    internal VmValue InvokeVm(CollectionMethod method, ReadOnlySpan<VmValue> arguments, SourceSpan span) =>
        InvokeCore(method, arguments.Length > 0 ? arguments[0] : default,
            arguments.Length > 1 ? arguments[1] : default, span);

    internal VmValue InvokeCore(CollectionMethod method, VmValue first, VmValue second, SourceSpan span)
    {
        if (method is CollectionMethod.Add or CollectionMethod.Append)
        {
            Add(first, span);
            return default;
        }

        lock (gate)
        {
            switch (method)
            {
                case CollectionMethod.Insert:
                    int position = CheckIndex(first.IntegerValue, allowEnd: true, span);
                    CheckCapacity(span);
                    elements.Insert(position, new CollectionValue(ElementType, second));
                    return default;
                case CollectionMethod.RemoveAt:
                    elements.RemoveAt(CheckIndex(first.IntegerValue, allowEnd: false, span));
                    return default;
                case CollectionMethod.Remove:
                    int match = IndexOf(first);
                    if (match < 0) return VmValue.FromBoolean(false);
                    elements.RemoveAt(match);
                    return VmValue.FromBoolean(true);
                case CollectionMethod.Contains:
                    return VmValue.FromBoolean(IndexOf(first) >= 0);
                case CollectionMethod.IndexOf:
                    return VmValue.FromInteger(IndexOf(first));
                case CollectionMethod.Clear:
                    elements.Clear();
                    return default;
                case CollectionMethod.ToArray:
                    return VmValue.FromObject(BasicArray.FromValues(ElementType, Snapshot(), span));
                default:
                    throw new InvalidOperationException($"Unresolved list method '{method}'.");
            }
        }
    }

    private int CheckIndex(long index, bool allowEnd, SourceSpan span)
    {
        if (index < 0 || index > elements.Count || (!allowEnd && index == elements.Count))
            throw new BasicException(span, $"List index {index} is out of bounds for count {elements.Count}.");
        return (int)index;
    }

    private int IndexOf(VmValue value)
    {
        value = CollectionMethods.Convert(ElementType, value);
        for (int i = 0; i < elements.Count; i++)
        {
            var stored = elements[i].Read(copy: false);
            bool equal = VmValue.TryBinary(VmBinaryOperator.Equal, stored, value, out var result)
                ? result.BooleanValue
                : RuntimeValues.AreEqual(stored.ToObject(), value.ToObject());
            if (equal) return i;
        }
        return -1;
    }

    private void CheckCapacity(SourceSpan span)
    {
        if (elements.Count == BasicArray.MaxLength)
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

    internal void CaptureTransactionReferences(TransactionSnapshot snapshot)
    {
        // A pair is immutable, but its stored references can reach mutable data.
        snapshot.Visit(keySnapshot);
        snapshot.Visit(valueSnapshot);
    }

    public object? ReadMember(string name) => name.ToUpperInvariant() switch
    {
        "KEY" => Key,
        "VALUE" => Value,
        _ => throw new InvalidOperationException($"Unresolved pair member '{name}'.")
    };
}

internal sealed class BasicDictionary(string keyType, string valueType)
{
    private struct Entry(VmValue key, CollectionValue value)
    {
        internal readonly VmValue Key = key;
        internal CollectionValue Value = value;
    }

    // Maintain insertion order across removal and reinsertion, while normalized
    // keys and primitive values live inline without per-access scalar boxing.
    private readonly LinkedList<Entry> entries = new();
    private readonly Dictionary<CollectionKey, LinkedListNode<Entry>> byKey = [];
    private readonly object gate = new();

    public string KeyType { get; } = keyType;
    public string ValueType { get; } = valueType;
    public string TypeName => GenericTypeNames.Format("Dictionary", [KeyType, ValueType]);
    public int Count { get { lock (gate) return byKey.Count; } }

    internal void CaptureTransactionState(TransactionSnapshot snapshot)
    {
        lock (gate)
        {
            var original = new (LinkedListNode<Entry> Node, Entry Value)[entries.Count];
            int i = 0;
            for (var node = entries.First; node is not null; node = node.Next)
            {
                var entry = node.Value;
                original[i++] = (node, entry);
                snapshot.Visit(entry.Key);
                entry.Value.CaptureTransactionReferences(snapshot);
            }

            snapshot.Remember(() =>
            {
                lock (gate)
                {
                    entries.Clear();
                    byKey.Clear();
                    foreach (var (node, entry) in original)
                    {
                        node.Value = entry;
                        entries.AddLast(node);
                        byKey.Add(new CollectionKey(entry.Key), node);
                    }
                }
            });
        }
    }

    public IEnumerable<KeyValuePair<object, Cell>> Entries
    {
        get
        {
            lock (gate)
            {
                var snapshot = new KeyValuePair<object, Cell>[entries.Count];
                int i = 0;
                for (var node = entries.First; node is not null; node = node.Next)
                {
                    ref var entry = ref node.ValueRef;
                    snapshot[i++] = new(entry.Key.ToObject()!, entry.Value.Address(ValueType));
                }
                return snapshot;
            }
        }
    }

#if !GEOBASIC_BROWSER
    // Capture detached, insertion-ordered database inputs without allocating
    // a temporary array of entries or materializing their stable Cell addresses.
    // DatabaseValue itself is immutable and defensively copies binary values.
    internal Dictionary<string, DatabaseValue> CaptureDatabaseValues(SourceSpan span)
    {
        lock (gate)
        {
            var snapshot = new Dictionary<string, DatabaseValue>(entries.Count, StringComparer.OrdinalIgnoreCase);
            for (var node = entries.First; node is not null; node = node.Next)
            {
                ref var entry = ref node.ValueRef;
                if (entry.Key.ToObject() is not string name || entry.Value.Read(copy: false).ToObject() is not DatabaseValue scalar)
                    throw new BasicException(span, "Database dictionaries require named DBValue entries. Use New DBValue(Nothing) for SQL NULL.");
                if (!snapshot.TryAdd(name, scalar))
                    throw new BasicException(span, $"Duplicate database column or parameter '{name}'.");
            }
            return snapshot;
        }
    }
#endif

    internal VmValue NormalizeVmKey(VmValue key, SourceSpan span)
    {
        key = CollectionMethods.Convert(KeyType, key);
        if (key.Kind == VmValueKind.Reference && key.ToObject() is null ||
            key.Kind == VmValueKind.Double && double.IsNaN(key.DoubleValue))
            throw new BasicException(span, "Invalid dictionary key.");
        return key;
    }

    public object Key(object? value, SourceSpan span) => NormalizeVmKey(VmValue.FromObject(value), span).ToObject()!;

    private LinkedListNode<Entry> Find(VmValue normalizedKey, SourceSpan span)
    {
        if (!byKey.TryGetValue(new CollectionKey(normalizedKey), out var node))
            throw new BasicException(span, "Dictionary key was not found.");
        return node;
    }

    public Cell ElementAt(object? key, SourceSpan span)
    {
        var converted = NormalizeVmKey(VmValue.FromObject(key), span);
        lock (gate)
            return Find(converted, span).ValueRef.Value.Address(ValueType);
    }

    internal VmValue ReadVmValueAt(VmValue key, SourceSpan span, bool copy = true)
    {
        var converted = NormalizeVmKey(key, span);
        lock (gate)
            return Find(converted, span).ValueRef.Value.Read(copy);
    }

    internal void AddInteger(long key, long value, SourceSpan span)
    {
        lock (gate)
            Add(VmValue.FromInteger(key), VmValue.FromInteger(value), span);
    }

    internal long ReadInteger(long key, SourceSpan span)
    {
        lock (gate)
            return Find(VmValue.FromInteger(key), span).ValueRef.Value.Read(copy: false).IntegerValue;
    }

    internal void SetInteger(long key, long value, SourceSpan span) =>
        SetVmValue(VmValue.FromInteger(key), VmValue.FromInteger(value), span);

    // The RHS has completed. An earlier captured key may have been inserted
    // or removed during RHS evaluation, so resolve it again at the store.
    public void Set(object key, object? value, SourceSpan span) =>
        SetVmValue(VmValue.FromObject(key), VmValue.FromObject(value), span);

    internal void SetVmValue(VmValue normalizedKey, VmValue value, SourceSpan span)
    {
        lock (gate)
        {
            if (byKey.TryGetValue(new CollectionKey(normalizedKey), out var node))
                node.ValueRef.Value.Assign(ValueType, value);
            else
                Add(normalizedKey, value, span);
        }
    }

    private void Add(VmValue key, VmValue value, SourceSpan span)
    {
        var lookup = new CollectionKey(key);
        if (byKey.Count == BasicArray.MaxLength)
        {
            if (byKey.ContainsKey(lookup))
                throw new BasicException(span, "Dictionary already contains this key.");
            throw new BasicException(span, $"Dictionary count cannot exceed {BasicArray.MaxLength}.");
        }
        var entry = new Entry(key, new CollectionValue(ValueType, value));
        var node = new LinkedListNode<Entry>(entry);
        if (!byKey.TryAdd(lookup, node))
            throw new BasicException(span, "Dictionary already contains this key.");
        entries.AddLast(node);
    }

    public object? Invoke(string name, object?[] arguments, SourceSpan span) =>
        InvokeCore(CollectionMethods.Decode(name),
            arguments.Length > 0 ? VmValue.FromObject(arguments[0]) : default,
            arguments.Length > 1 ? VmValue.FromObject(arguments[1]) : default, span).ToObject();

    internal VmValue InvokeVm(CollectionMethod method, ReadOnlySpan<VmValue> arguments, SourceSpan span) =>
        InvokeCore(method, arguments.Length > 0 ? arguments[0] : default,
            arguments.Length > 1 ? arguments[1] : default, span);

    internal VmValue InvokeCore(CollectionMethod method, VmValue first, VmValue second, SourceSpan span)
    {
        lock (gate)
        {
            switch (method)
            {
                case CollectionMethod.Add:
                    Add(NormalizeVmKey(first, span), second, span);
                    return default;
                case CollectionMethod.ContainsKey:
                    return VmValue.FromBoolean(byKey.ContainsKey(new CollectionKey(NormalizeVmKey(first, span))));
                case CollectionMethod.Remove:
                    if (!byKey.Remove(new CollectionKey(NormalizeVmKey(first, span)), out var removed))
                        return VmValue.FromBoolean(false);
                    entries.Remove(removed);
                    return VmValue.FromBoolean(true);
                case CollectionMethod.Clear:
                    byKey.Clear();
                    entries.Clear();
                    return default;
                case CollectionMethod.Keys:
                    return VmValue.FromObject(BasicArray.FromValues(KeyType,
                        entries.Select(entry => entry.Key.ToObject()).ToArray(), span));
                case CollectionMethod.Values:
                    return VmValue.FromObject(BasicArray.FromValues(ValueType,
                        entries.Select(entry => entry.Value.Read(copy: false).ToObject()).ToArray(), span));
                default:
                    throw new InvalidOperationException($"Unresolved dictionary method '{method}'.");
            }
        }
    }
}
