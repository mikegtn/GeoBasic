using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GeoBasic.Core;

// Services for the generated, confined CLR collection graph. The collections
// remain real typed CLR instances; these helpers enforce language checks at the
// same evaluation boundaries as the portable bytecode representation.
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ClrCollectionRuntime
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ListIndex<T>(List<T> list, long index, bool allowEnd, ClrClassFaultContext context, int span)
    {
        int count = list.Count;
        if (index < 0 || index > count || (!allowEnd && index == count))
            throw ListIndexFault(index, count, context, span);
        return (int)index;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ListAdd<T>(List<T> list, T value, ClrClassFaultContext context, int span)
    {
        if (list.Count >= BasicArray.MaxLength)
            throw ListCapacityFault(context, span);
        list.Add(value);
    }

    // Reservation is speculative and count-neutral. Only small, provably
    // bounded append loops bypass the per-insertion count check.
    public static bool TryPrepareListRange<T>(List<T>? list, long start, long end)
    {
        const int maximumReservation = 16_384;
        if (list is null || start > end || end == long.MaxValue)
            return false;
        ulong distance = unchecked((ulong)end - (ulong)start);
        int remaining = Math.Min(maximumReservation, BasicArray.MaxLength) - list.Count;
        if (remaining <= 0 || distance >= (ulong)remaining)
            return false;
        try
        {
            list.EnsureCapacity(list.Count + (int)distance + 1);
            return true;
        }
        catch (OutOfMemoryException)
        {
            // Keep the ordinary per-insert allocation and RHS fault order on
            // a resource failure in this optional fast path.
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ListInsert<T>(List<T> list, long index, T value, ClrClassFaultContext context, int span)
    {
        int position = ListIndex(list, index, true, context, span);
        if (list.Count >= BasicArray.MaxLength)
            throw ListCapacityFault(context, span);
        list.Insert(position, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ListRemoveAt<T>(List<T> list, long index, ClrClassFaultContext context, int span) =>
        list.RemoveAt(ListIndex(list, index, false, context, span));

    // CLR Double.Equals equates NaNs; GeoBasic's numeric equality does not.
    // For an ordinary non-NaN search the typed CLR equality gives the same
    // result, including both representations of zero.
    public static long ListIndexOf<T>(List<T> list, T value) =>
        value is double number && double.IsNaN(number) ? -1 : list.IndexOf(value);

    public static bool ListContains<T>(List<T> list, T value) =>
        !(value is double number && double.IsNaN(number)) && list.Contains(value);

    public static bool ListRemove<T>(List<T> list, T value) =>
        !(value is double number && double.IsNaN(number)) && list.Remove(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TKey DictionaryKey<TKey>(TKey key, ClrClassFaultContext context, int span) where TKey : notnull
    {
        if (key is null || key is double number && double.IsNaN(number))
            throw InvalidKeyFault(context, span);
        return key;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TValue DictionaryGet<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key,
        ClrClassFaultContext context, int span) where TKey : notnull
    {
        if (!dictionary.TryGetValue(DictionaryKey(key, context, span), out var value))
            throw MissingKeyFault(context, span);
        return value;
    }

    // The emitter uses this address only for an already recognised read/write
    // of the same key with no intervening structural mutation. Looking up the
    // existing slot must still fault on a missing key before the RHS completes.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref TValue DictionaryExistingValueAddress<TKey, TValue>(Dictionary<TKey, TValue> dictionary,
        TKey normalizedKey, ClrClassFaultContext context, int span) where TKey : notnull
    {
        ref TValue value = ref CollectionsMarshal.GetValueRefOrNullRef(dictionary, DictionaryKey(normalizedKey, context, span));
        if (Unsafe.IsNullRef(ref value))
            throw MissingKeyFault(context, span);
        return ref value;
    }

    // A step-one loop that inserts its Integer induction variable exactly once
    // per iteration can reserve the required capacity on an empty dictionary.
    // Keep speculative allocation bounded, even when a value expression faults
    // before insertion. A false result leaves the original collection intact.
    public static bool TryPrepareDictionaryRange<TValue>(Dictionary<long, TValue>? dictionary, long start, long end)
    {
        const int maximumReservation = 16_384;
        if (dictionary is null || dictionary.Count != 0 || start > end || end == long.MaxValue)
            return false;
        ulong distance = unchecked((ulong)end - (ulong)start);
        if (distance >= (ulong)Math.Min(maximumReservation, BasicArray.MaxLength))
            return false;
        try
        {
            dictionary.EnsureCapacity((int)distance + 1);
            return true;
        }
        catch (OutOfMemoryException)
        {
            // Reservation is optional. Let the ordinary loop evaluate each
            // value and request only the storage it actually needs.
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void DictionarySet<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key, TValue value,
        ClrClassFaultContext context, int span) where TKey : notnull
    {
        key = DictionaryKey(key, context, span);
        if (dictionary.Count >= BasicArray.MaxLength && !dictionary.ContainsKey(key))
            throw DictionaryCapacityFault(context, span);
        dictionary[key] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void DictionaryAdd<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key, TValue value,
        ClrClassFaultContext context, int span) where TKey : notnull
    {
        key = DictionaryKey(key, context, span);
        if (dictionary.Count >= BasicArray.MaxLength)
            throw dictionary.ContainsKey(key) ? DuplicateKeyFault(context, span) : DictionaryCapacityFault(context, span);
        if (!dictionary.TryAdd(key, value))
            throw DuplicateKeyFault(context, span);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool DictionaryContainsKey<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key,
        ClrClassFaultContext context, int span) where TKey : notnull => dictionary.ContainsKey(DictionaryKey(key, context, span));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool DictionaryRemove<TKey, TValue>(Dictionary<TKey, TValue> dictionary, TKey key,
        ClrClassFaultContext context, int span) where TKey : notnull => dictionary.Remove(DictionaryKey(key, context, span));

    // A plan that observes dictionary order uses the CLR's ordered dictionary.
    // An insertion or reinsertion on it appends to logical insertion order.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TValue OrderedGet<TKey, TValue>(OrderedDictionary<TKey, TValue> dictionary, TKey key,
        ClrClassFaultContext context, int span) where TKey : notnull
    {
        if (!dictionary.TryGetValue(DictionaryKey(key, context, span), out var value))
            throw MissingKeyFault(context, span);
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void OrderedSet<TKey, TValue>(OrderedDictionary<TKey, TValue> dictionary, TKey key, TValue value,
        ClrClassFaultContext context, int span) where TKey : notnull
    {
        key = DictionaryKey(key, context, span);
        if (dictionary.Count >= BasicArray.MaxLength && !dictionary.ContainsKey(key))
            throw DictionaryCapacityFault(context, span);
        dictionary[key] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void OrderedAdd<TKey, TValue>(OrderedDictionary<TKey, TValue> dictionary, TKey key, TValue value,
        ClrClassFaultContext context, int span) where TKey : notnull
    {
        key = DictionaryKey(key, context, span);
        if (dictionary.Count >= BasicArray.MaxLength)
            throw dictionary.ContainsKey(key) ? DuplicateKeyFault(context, span) : DictionaryCapacityFault(context, span);
        if (!dictionary.TryAdd(key, value))
            throw DuplicateKeyFault(context, span);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool OrderedContainsKey<TKey, TValue>(OrderedDictionary<TKey, TValue> dictionary, TKey key,
        ClrClassFaultContext context, int span) where TKey : notnull => dictionary.ContainsKey(DictionaryKey(key, context, span));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool OrderedRemove<TKey, TValue>(OrderedDictionary<TKey, TValue> dictionary, TKey key,
        ClrClassFaultContext context, int span) where TKey : notnull => dictionary.Remove(DictionaryKey(key, context, span));

    public static TKey[] OrderedKeys<TKey, TValue>(OrderedDictionary<TKey, TValue> dictionary) where TKey : notnull =>
        dictionary.Keys.ToArray();

    public static TValue[] OrderedValues<TKey, TValue>(OrderedDictionary<TKey, TValue> dictionary) where TKey : notnull =>
        dictionary.Values.ToArray();

    public static string[] NewStringArray(long length, ClrClassFaultContext context, int span)
    {
        var result = new string[context.CheckArrayLength(length, span)];
        Array.Fill(result, string.Empty);
        return result;
    }

    // Keep diagnostics out of the hot generated loop bodies while retaining
    // their exact source positions and messages on exceptional paths.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static BasicException ListIndexFault(long index, int count, ClrClassFaultContext context, int span) =>
        new(context.SpanAt(span), $"List index {index} is out of bounds for count {count}.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static BasicException ListCapacityFault(ClrClassFaultContext context, int span) =>
        new(context.SpanAt(span), $"List count cannot exceed {BasicArray.MaxLength}.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static BasicException InvalidKeyFault(ClrClassFaultContext context, int span) =>
        new(context.SpanAt(span), "Invalid dictionary key.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static BasicException MissingKeyFault(ClrClassFaultContext context, int span) =>
        new(context.SpanAt(span), "Dictionary key was not found.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static BasicException DuplicateKeyFault(ClrClassFaultContext context, int span) =>
        new(context.SpanAt(span), "Dictionary already contains this key.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static BasicException DictionaryCapacityFault(ClrClassFaultContext context, int span) =>
        new(context.SpanAt(span), $"Dictionary count cannot exceed {BasicArray.MaxLength}.");
}
