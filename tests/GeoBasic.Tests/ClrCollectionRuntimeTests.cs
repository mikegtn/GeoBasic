using GeoBasic.Core;

internal static class ClrCollectionRuntimeTests
{
    public static void ExecutionParity()
    {
        var span = new SourceSpan(13, 7) { SourceName = "collections.bas" };
        var context = new ClrClassFaultContext([span]);
        const int location = 0;
        int maximum = BasicArray.MaxLength;

        var list = new List<long>(Enumerable.Repeat(0L, maximum));
        Require(ClrCollectionRuntime.ListIndex(list, maximum - 1L, false, context, location) == maximum - 1);
        Require(ClrCollectionRuntime.ListIndex(list, maximum, true, context, location) == maximum);
        ExpectFault(() => ClrCollectionRuntime.ListIndex(list, long.MaxValue, false, context, location),
            $"List index {long.MaxValue} is out of bounds for count {maximum}.", span);
        ExpectFault(() => ClrCollectionRuntime.ListInsert(list, -1, 3L, context, location),
            $"List index -1 is out of bounds for count {maximum}.", span);
        ExpectFault(() => ClrCollectionRuntime.ListAdd(list, 3L, context, location),
            $"List count cannot exceed {maximum}.", span);
        ExpectFault(() => ClrCollectionRuntime.ListInsert(list, 0, 3L, context, location),
            $"List count cannot exceed {maximum}.", span);
        Require(list.Count == maximum && list[0] == 0);

        CheckListRangeReservation();
        CheckDictionaryLimits(context, span, maximum);
        CheckDictionaryAddress(context, span);
        CheckDictionaryRangeReservation();
        CheckDoubleEquality(context, span);
        CheckOrdering(context, span);

        string[] strings = ClrCollectionRuntime.NewStringArray(2, context, location);
        Require(strings.Length == 2 && strings[0] == "" && strings[1] == "");
        ExpectFault(() => ClrCollectionRuntime.NewStringArray(-1, context, location),
            $"Array length must be between 0 and {maximum}.", span);
    }

    private static void CheckDictionaryLimits(ClrClassFaultContext context, SourceSpan span, int maximum)
    {
        var dictionary = new Dictionary<long, long>(maximum);
        var ordered = new OrderedDictionary<long, long>(maximum);
        for (long key = 0; key < maximum; key++)
        {
            dictionary.Add(key, key);
            ordered.Add(key, key);
        }

        ExpectFault(() => ClrCollectionRuntime.DictionaryAdd(dictionary, 0L, 17L, context, 0),
            "Dictionary already contains this key.", span);
        ExpectFault(() => ClrCollectionRuntime.DictionaryAdd(dictionary, -1L, 17L, context, 0),
            $"Dictionary count cannot exceed {maximum}.", span);
        ExpectFault(() => ClrCollectionRuntime.DictionarySet(dictionary, -1L, 17L, context, 0),
            $"Dictionary count cannot exceed {maximum}.", span);
        ExpectFault(() => ClrCollectionRuntime.DictionaryGet(dictionary, -1L, context, 0),
            "Dictionary key was not found.", span);
        ClrCollectionRuntime.DictionarySet(dictionary, 0L, 17L, context, 0);
        Require(dictionary.Count == maximum && dictionary[0] == 17 && !dictionary.ContainsKey(-1));

        ExpectFault(() => ClrCollectionRuntime.OrderedAdd(ordered, 0L, 17L, context, 0),
            "Dictionary already contains this key.", span);
        ExpectFault(() => ClrCollectionRuntime.OrderedAdd(ordered, -1L, 17L, context, 0),
            $"Dictionary count cannot exceed {maximum}.", span);
        ExpectFault(() => ClrCollectionRuntime.OrderedSet(ordered, -1L, 17L, context, 0),
            $"Dictionary count cannot exceed {maximum}.", span);
        ExpectFault(() => ClrCollectionRuntime.OrderedGet(ordered, -1L, context, 0),
            "Dictionary key was not found.", span);
        ClrCollectionRuntime.OrderedSet(ordered, 0L, 17L, context, 0);
        Require(ordered.Count == maximum && ordered[0L] == 17 && !ordered.ContainsKey(-1));
    }

    private static void CheckDoubleEquality(ClrClassFaultContext context, SourceSpan span)
    {
        var list = new List<double> { double.NaN, -0.0, 4.5 };
        Require(!ClrCollectionRuntime.ListContains(list, double.NaN));
        Require(ClrCollectionRuntime.ListIndexOf(list, double.NaN) == -1);
        Require(!ClrCollectionRuntime.ListRemove(list, double.NaN));
        Require(ClrCollectionRuntime.ListIndexOf(list, +0.0) == 1);
        Require(ClrCollectionRuntime.ListRemove(list, +0.0) && list.Count == 2 && double.IsNaN(list[0]));

        var dictionary = new Dictionary<double, long>();
        var ordered = new OrderedDictionary<double, long>();
        ExpectFault(() => ClrCollectionRuntime.DictionaryKey(double.NaN, context, 0), "Invalid dictionary key.", span);
        ExpectFault(() => ClrCollectionRuntime.DictionaryKey<string>(null!, context, 0), "Invalid dictionary key.", span);
        ExpectFault(() => ClrCollectionRuntime.DictionaryAdd(dictionary, double.NaN, 1L, context, 0),
            "Invalid dictionary key.", span);
        ExpectFault(() => ClrCollectionRuntime.OrderedAdd(ordered, double.NaN, 1L, context, 0),
            "Invalid dictionary key.", span);
        Require(dictionary.Count == 0 && ordered.Count == 0);
        ClrCollectionRuntime.DictionaryAdd(dictionary, -0.0, 1L, context, 0);
        ClrCollectionRuntime.OrderedAdd(ordered, -0.0, 1L, context, 0);
        Require(ClrCollectionRuntime.DictionaryGet(dictionary, +0.0, context, 0) == 1);
        Require(ClrCollectionRuntime.OrderedGet(ordered, +0.0, context, 0) == 1);
    }

    private static void CheckDictionaryAddress(ClrClassFaultContext context, SourceSpan span)
    {
        var dictionary = new Dictionary<long, long> { [3] = 5 };
        ExpectFault(() => _ = ClrCollectionRuntime.DictionaryExistingValueAddress(dictionary, 4L, context, 0),
            "Dictionary key was not found.", span);
        Require(dictionary.Count == 1 && !dictionary.ContainsKey(4));

        ref long address = ref ClrCollectionRuntime.DictionaryExistingValueAddress(dictionary, 3L, context, 0);
        address += 2;
        Require(dictionary.Count == 1 && dictionary[3] == 7);
    }

    private static void CheckListRangeReservation()
    {
        var list = new List<long>();
        Require(!ClrCollectionRuntime.TryPrepareListRange<long>(null, 0, 7));
        Require(!ClrCollectionRuntime.TryPrepareListRange(list, long.MaxValue, -1));
        Require(!ClrCollectionRuntime.TryPrepareListRange(list, long.MinValue, long.MaxValue));
        Require(!ClrCollectionRuntime.TryPrepareListRange(list, long.MaxValue - 1, long.MaxValue));
        Require(!ClrCollectionRuntime.TryPrepareListRange(list, 0, BasicArray.MaxLength));
        Require(list.Count == 0 && list.Capacity == 0);
        Require(ClrCollectionRuntime.TryPrepareListRange(list, -100, 3995));
        Require(list.Count == 0 && list.Capacity >= 4096);
        list.Add(9);
        Require(ClrCollectionRuntime.TryPrepareListRange(list, long.MinValue, long.MinValue + 3));
        Require(list.Count == 1 && list[0] == 9);
        var full = new List<long>(Enumerable.Repeat(0L, BasicArray.MaxLength));
        Require(!ClrCollectionRuntime.TryPrepareListRange(full, 0, 0));
        Require(full.Count == BasicArray.MaxLength);
    }

    private static void CheckDictionaryRangeReservation()
    {
        var dictionary = new Dictionary<long, long>();
        Require(!ClrCollectionRuntime.TryPrepareDictionaryRange<long>(null, 0, 7));
        Require(!ClrCollectionRuntime.TryPrepareDictionaryRange(dictionary, 1, 0));
        Require(!ClrCollectionRuntime.TryPrepareDictionaryRange(dictionary, long.MinValue, long.MaxValue));
        Require(!ClrCollectionRuntime.TryPrepareDictionaryRange(dictionary, long.MaxValue - 1, long.MaxValue));
        Require(!ClrCollectionRuntime.TryPrepareDictionaryRange(dictionary, 0, BasicArray.MaxLength));
        Require(dictionary.Count == 0 && dictionary.EnsureCapacity(0) == 0);

        Require(ClrCollectionRuntime.TryPrepareDictionaryRange(dictionary, -100, 3995));
        Require(dictionary.Count == 0 && dictionary.EnsureCapacity(0) >= 4096);

        dictionary.Add(8, 9);
        int capacity = dictionary.EnsureCapacity(0);
        Require(!ClrCollectionRuntime.TryPrepareDictionaryRange(dictionary, 0, 8191));
        Require(dictionary.Count == 1 && dictionary[8] == 9 && dictionary.EnsureCapacity(0) == capacity);

        var extreme = new Dictionary<long, long>();
        Require(ClrCollectionRuntime.TryPrepareDictionaryRange(extreme, long.MinValue, long.MinValue + 3));
        Require(extreme.Count == 0 && extreme.EnsureCapacity(0) >= 4);
    }

    private static void CheckOrdering(ClrClassFaultContext context, SourceSpan span)
    {
        var dictionary = new OrderedDictionary<string, long>();
        ClrCollectionRuntime.OrderedAdd(dictionary, "a", 1L, context, 0);
        ClrCollectionRuntime.OrderedAdd(dictionary, "b", 2L, context, 0);
        ClrCollectionRuntime.OrderedAdd(dictionary, "A", 3L, context, 0);
        Require(ClrCollectionRuntime.OrderedRemove(dictionary, "b", context, 0));
        Require(!ClrCollectionRuntime.OrderedRemove(dictionary, "absent", context, 0));
        var originalKeys = ClrCollectionRuntime.OrderedKeys(dictionary);
        var originalValues = ClrCollectionRuntime.OrderedValues(dictionary);
        ClrCollectionRuntime.OrderedSet(dictionary, "a", 4L, context, 0);
        ClrCollectionRuntime.OrderedSet(dictionary, "b", 5L, context, 0);

        Require(ClrCollectionRuntime.OrderedKeys(dictionary).SequenceEqual(new[] { "a", "A", "b" }));
        Require(ClrCollectionRuntime.OrderedValues(dictionary).SequenceEqual(new[] { 4L, 3L, 5L }));
        Require(originalKeys.SequenceEqual(new[] { "a", "A" }) && originalValues.SequenceEqual(new[] { 1L, 3L }));
        ExpectFault(() => ClrCollectionRuntime.OrderedAdd(dictionary, "a", 8L, context, 0),
            "Dictionary already contains this key.", span);
        Require(dictionary.Count == 3);
    }

    private static void ExpectFault(Action action, string message, SourceSpan span)
    {
        try { action(); }
        catch (BasicException error) when (error.Message == message && error.Span == span) { return; }
        throw new InvalidOperationException($"Expected collection fault {message} at {span}.");
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Direct CLR collection semantic invariant failed.");
    }
}
