using ObjectInstance = GeoBasic.Core.Interpreter.ObjectInstance;

namespace GeoBasic.Core;

/// <summary>
/// Captures the reachable language-owned storage at a transaction boundary.
/// The original objects, backing arrays and addressable cells remain live; only
/// their values and collection topology are saved. The caller ensures exclusive
/// access throughout capture, execution and restoration.
/// </summary>
internal sealed class TransactionSnapshot
{
    private readonly HashSet<object> visited = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<object> pending = new();
    private readonly List<(Cell Cell, VmValue Value)> cells = [];
    private readonly List<Action> structuralRestores = [];

    private TransactionSnapshot() { }

    internal static TransactionSnapshot Capture(IEnumerable<Cell> roots)
    {
        var snapshot = new TransactionSnapshot();
        foreach (var root in roots)
            snapshot.Visit(root);

        while (snapshot.pending.TryPop(out var current))
        {
            switch (current)
            {
                case Cell cell:
                    var value = cell.ReadVmValue(copy: false);
                    snapshot.cells.Add((cell, value));
                    snapshot.Visit(value);
                    break;
                case BasicRecord record:
                    foreach (var field in record.Fields.Values)
                        snapshot.Visit(field);
                    break;
                case ObjectInstance instance:
                    instance.CaptureTransactionState(snapshot);
                    break;
                case BasicArray array:
                    array.CaptureTransactionState(snapshot);
                    break;
                case BasicList list:
                    list.CaptureTransactionState(snapshot);
                    break;
                case BasicDictionary dictionary:
                    dictionary.CaptureTransactionState(snapshot);
                    break;
                case BasicKeyValuePair pair:
                    pair.CaptureTransactionReferences(snapshot);
                    break;
            }
        }

        // The traversal sets are needed only during capture. The saved cells
        // and structural actions retain everything required for restoration.
        snapshot.visited.Clear();
        snapshot.visited.TrimExcess();
        snapshot.pending.TrimExcess();
        return snapshot;
    }

    // Ignore immutable scalars and native resources. Resource operations are
    // subject to the transaction's effect policy rather than graph restoration.
    internal void Visit(object? value)
    {
        if (value is (Cell or BasicRecord or ObjectInstance or BasicArray or BasicList or BasicDictionary or BasicKeyValuePair) &&
            visited.Add(value))
            pending.Push(value);
    }

    internal void Visit(VmValue value)
    {
        if (value.Kind == VmValueKind.Reference)
            Visit(value.ToObject());
    }

    internal void Remember(Action restore) => structuralRestores.Add(restore);

    // Compact backing storage can be captured without manufacturing a Cell
    // wrapper for each array element or scalar object field.
    internal T[] CaptureArray<T>(T[] live)
    {
        var original = (T[])live.Clone();
        Remember(() => Array.Copy(original, live, original.Length));
        return original;
    }

    internal void Restore()
    {
        foreach (var (cell, value) in cells)
            cell.RestoreTransactionValue(value);
        foreach (var restore in structuralRestores)
            restore();
    }
}
