namespace GeoBasic.Core;

internal enum CollectionMethod
{
    Unknown, Add, Append, Insert, RemoveAt, Remove, Contains, IndexOf, Clear, ToArray,
    ContainsKey, Keys, Values
}

internal static class CollectionMethods
{
    internal static CollectionMethod Decode(string name) => name.ToUpperInvariant() switch
    {
        "ADD" => CollectionMethod.Add,
        "APPEND" => CollectionMethod.Append,
        "INSERT" => CollectionMethod.Insert,
        "REMOVEAT" => CollectionMethod.RemoveAt,
        "REMOVE" => CollectionMethod.Remove,
        "CONTAINS" => CollectionMethod.Contains,
        "INDEXOF" => CollectionMethod.IndexOf,
        "CLEAR" => CollectionMethod.Clear,
        "TOARRAY" => CollectionMethod.ToArray,
        "CONTAINSKEY" => CollectionMethod.ContainsKey,
        "KEYS" => CollectionMethod.Keys,
        "VALUES" => CollectionMethod.Values,
        _ => CollectionMethod.Unknown
    };

    internal static VmValue Convert(string typeName, VmValue value)
    {
        if (value.Kind == VmValueKind.Integer && DecimalSupport.IsDecimal(typeName))
            return VmValue.FromObject((decimal)value.IntegerValue);
        if (value.Kind == VmValueKind.Integer && typeName.Equals("Double", StringComparison.OrdinalIgnoreCase))
            return VmValue.FromDouble(value.IntegerValue);
        return value.Copy();
    }
}

// Scalar entries are stored inline. Materialize a cell only when an operation
// needs entry identity, e.g. to capture an indexed assignment before its RHS.
// Once materialized the cell stays with its entry through insertions and removals.
internal struct CollectionValue
{
    private VmValue value;
    private Cell? address;

    internal CollectionValue(string typeName, VmValue value)
    {
        if (value.Kind == VmValueKind.Reference && value.ToObject() is BasicRecord)
        {
            this.value = default;
            address = new Cell(typeName, value);
        }
        else
        {
            this.value = CollectionMethods.Convert(typeName, value);
            address = null;
        }
    }

    internal readonly VmValue Read(bool copy = true) => address is null
        ? copy ? value.Copy() : value
        : address.ReadVmValue(copy);

    internal Cell Address(string typeName)
    {
        if (address is null)
        {
            address = new Cell(typeName, value);
            value = default;
        }
        return address;
    }

    internal void Assign(string typeName, VmValue replacement)
    {
        if (address is not null)
            address.AssignVmValue(replacement);
        else
            this = new CollectionValue(typeName, replacement);
    }

    // Preserve an already-materialised address and traverse the actual value
    // for an inline entry. Capturing must not manufacture new entry addresses.
    internal readonly void CaptureTransactionReferences(TransactionSnapshot snapshot)
    {
        if (address is not null)
            snapshot.Visit(address);
        else
            snapshot.Visit(value);
    }
}

// All permitted dictionary key types are immutable scalars or enum values.
// Preserve CLR equality for normalized keys, including positive and negative zero.
internal readonly struct CollectionKey(VmValue value) : IEquatable<CollectionKey>
{
    public VmValue Value { get; } = value;

    public bool Equals(CollectionKey other) => Value.Kind == other.Value.Kind && Value.Kind switch
    {
        VmValueKind.Integer => Value.IntegerValue == other.Value.IntegerValue,
        VmValueKind.Boolean => Value.BooleanValue == other.Value.BooleanValue,
        VmValueKind.Double => Value.DoubleValue.Equals(other.Value.DoubleValue),
        _ => Equals(Value.ToObject(), other.Value.ToObject())
    };

    public override bool Equals(object? other) => other is CollectionKey key && Equals(key);
    public override int GetHashCode() => Value.Kind switch
    {
        VmValueKind.Integer => Value.IntegerValue.GetHashCode(),
        VmValueKind.Boolean => Value.BooleanValue.GetHashCode(),
        VmValueKind.Double => Value.DoubleValue.GetHashCode(),
        _ => Value.ToObject()?.GetHashCode() ?? 0
    };
}
