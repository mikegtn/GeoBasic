using System.Diagnostics;

namespace GeoBasic.Core;

internal sealed partial class BasicUiElement
{
    // A query binding owns the displayed collection. Its polling state lives
    // on the control rather than on an interpreter that may finish execution.
    private sealed class QueryBinding(BasicDatabase database, DatabaseQuery query, string[] headings, TimeSpan interval)
    {
        internal BasicDatabase Database { get; } = database;
        internal DatabaseQuery Query { get; } = query;
        internal string[] Headings { get; } = headings;
        internal TimeSpan Interval { get; } = interval;
        internal object RefreshGate { get; } = new();
        internal long LastRefresh { get; set; }
    }

    private QueryBinding? queryBinding;

    internal void BindQuery(BasicDatabase database, DatabaseQuery query, TimeSpan interval,
        IUiBindingContext context, SourceSpan span)
    {
        if (Kind is not ("DataGrid" or "ListBox" or "ComboBox"))
            throw new BasicException(span, "BindQuery is only valid on a DataGrid, ListBox or ComboBox.");
        string[] headings = query.OutputColumns.ToArray();
        if (headings.Length == 0)
            throw new BasicException(span, "BindQuery requires explicit projected columns with stable output names.");
        if (Kind != "DataGrid" && headings.Length != 1)
            throw new BasicException(span, "ListBox and ComboBox BindQuery require exactly one projected column.");
        if (headings.Any(heading => heading.Contains('\0')))
            throw new BasicException(span, "UI headings cannot contain NUL characters.");

        var binding = new QueryBinding(database, query, headings, interval);
        var result = context.ReadQuery(database, query, skipBusy: false, span)!;
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            ApplyQueryResult(binding, result, span);
            // A DataGrid's headings and data must have the same owner. Keep
            // independent bindings such as a two-way SelectedIndex.
            if (Kind == "DataGrid")
            {
                bindings.Remove("Columns");
                bindings.Remove("Data");
            }
            else
                bindings.Remove("Items");
            binding.LastRefresh = Stopwatch.GetTimestamp();
            queryBinding = binding;
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    // Called under TreeGate by the ordinary binding and Unbind methods.
    private bool UnbindDatabaseProperty(string property)
    {
        if (queryBinding is null)
            return false;
        bool ownsProperty = Kind == "DataGrid"
            ? property.Equals("Data", StringComparison.OrdinalIgnoreCase) ||
              property.Equals("Columns", StringComparison.OrdinalIgnoreCase)
            : property.Equals("Items", StringComparison.OrdinalIgnoreCase);
        if (ownsProperty)
            queryBinding = null;
        return ownsProperty;
    }

    internal BasicUiElement[] DatabaseBoundElements()
    {
        lock (TreeGate)
            return Descendants().Where(element => element.queryBinding is not null).ToArray();
    }

    internal bool HasPollingDatabaseQuery()
    {
        lock (TreeGate)
            return Descendants().Any(element => element.queryBinding is { } binding && binding.Interval > TimeSpan.Zero);
    }

    internal bool RefreshDatabaseQuery(IUiBindingContext context, SourceSpan span, bool force, bool skipBusy)
    {
        QueryBinding? binding;
        lock (TreeGate) binding = queryBinding;
        if (binding is null || !force && binding.Interval == TimeSpan.Zero)
            return false;
        if (Monitor.IsEntered(binding.RefreshGate) || !Monitor.TryEnter(binding.RefreshGate))
        {
            if (skipBusy) return false;
            throw new BasicException(span, "The database query binding is already refreshing.");
        }

        try
        {
            if (!force && Stopwatch.GetElapsedTime(binding.LastRefresh) < binding.Interval)
                return false;
            lock (TreeGate)
                if (!ReferenceEquals(queryBinding, binding)) return false;

            // Do not hold TreeGate during database I/O. A toolkit or another
            // execution may need to take a snapshot of the UI in the meantime.
            var result = context.ReadQuery(binding.Database, binding.Query, skipBusy, span);
            if (result is null) return false;
            binding.LastRefresh = Stopwatch.GetTimestamp();
            lock (TreeGate)
                return ReferenceEquals(queryBinding, binding) && ApplyQueryResult(binding, result, span);
        }
        finally { Monitor.Exit(binding.RefreshGate); }
    }

    // Validate and replace collection contents and headings together. Snapshot
    // versions are unchanged when the rendered values did not change.
    private bool ApplyQueryResult(QueryBinding binding, CsvTable result, SourceSpan span)
    {
        bool changed;
        if (Kind == "DataGrid")
        {
            ValidateGridData(binding.Headings, result, span);
            changed = !columns.SequenceEqual(binding.Headings) || !SameTable(data, result);
            if (changed)
            {
                columns = binding.Headings;
                data = result;
            }
        }
        else
        {
            string[] choices = result.SnapshotRows().Select(row => row[0]).ToArray();
            if (choices.Any(choice => choice.Contains('\0')))
                throw new BasicException(span, "UI collection strings cannot contain NUL characters.");
            changed = !items.SequenceEqual(choices);
            if (changed)
                items = choices;
        }
        if (selectedIndex >= SelectionCount)
        {
            // SelectionRevision acknowledges a delivered native event. A
            // changed collection already tells every toolkit to rebuild and
            // apply the new model selection, without acknowledging extra events.
            selectedIndex = -1;
            changed = true;
        }
        return changed;
    }

    private static bool SameTable(CsvTable? left, CsvTable right) =>
        left is not null && left.Columns == right.Columns && left.Rows == right.Rows &&
        left.SnapshotRows().Zip(right.SnapshotRows()).All(pair => pair.First.SequenceEqual(pair.Second));
}

internal sealed partial class BasicUiWindow
{
    private bool RefreshDatabaseQueries(IUiBindingContext context, SourceSpan span, bool force, bool skipBusy)
    {
        bool changed = false;
        foreach (var element in Root.DatabaseBoundElements())
            changed |= element.RefreshDatabaseQuery(context, span, force, skipBusy);
        return changed;
    }
}
