using System.Diagnostics;

namespace GeoBasic.Core;

internal sealed record UiQueryResult(IDatabaseConnection Connection, CsvTable Display, IReadOnlyList<DatabaseRow> Rows);

internal sealed partial class BasicUiElement
{
    // A query binding owns the displayed collection. Its polling state lives
    // on the control rather than on an interpreter that may finish execution.
    private sealed class QueryBinding(BasicDatabase database, DatabaseQuery query, string[] headings, TimeSpan interval,
        DatabaseUiEditBinding? editing)
    {
        internal BasicDatabase Database { get; } = database;
        internal DatabaseQuery Query { get; } = query;
        internal string[] Headings { get; } = headings;
        internal TimeSpan Interval { get; } = interval;
        internal DatabaseUiEditBinding? Editing { get; } = editing;
        internal IDatabaseConnection? Connection { get; set; }
        internal IReadOnlyList<DatabaseRow> RawRows { get; set; } = [];
        internal object RefreshGate { get; } = new();
        internal long LastRefresh { get; set; }
    }

    private QueryBinding? queryBinding;
    private long gridRevision;

    private bool IsEditableGrid => queryBinding?.Editing is not null;
    private IReadOnlyList<int>? EditableGridIndices => queryBinding?.Editing?.EditableColumns;

    private string[] EditableGridHeadings => EditableGridIndices?.Select(index => queryBinding!.Headings[index]).ToArray() ?? [];

    internal void BindQuery(BasicDatabase database, DatabaseQuery query, TimeSpan interval,
        IUiBindingContext context, SourceSpan span, DatabaseUiEditBinding? editing = null)
    {
        if (Kind is not ("DataGrid" or "ListBox" or "ComboBox"))
            throw new BasicException(span, "BindQuery is only valid on a DataGrid, ListBox or ComboBox.");
        string[] headings = query.OutputColumns.ToArray();
        if (headings.Length == 0)
            throw new BasicException(span, "BindQuery requires explicit projected columns with stable output names.");
        if (Kind != "DataGrid" && headings.Length != 1)
            throw new BasicException(span, "ListBox and ComboBox BindQuery require exactly one projected column.");
        if (editing is not null && Kind != "DataGrid")
            throw new BasicException(span, "BindEditableQuery is only valid on a DataGrid.");
        if (headings.Any(heading => heading.Contains('\0')))
            throw new BasicException(span, "UI headings cannot contain NUL characters.");

        var binding = new QueryBinding(database, query, headings, interval, editing);
        var result = context.ReadQuery(database, query, skipBusy: false, span, editing)!;
        binding.Connection = result.Connection;
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            ApplyQueryResult(binding, result, span);
            // Even identical rows in a replacement binding represent a new
            // edit target. Invalidate native edit events from the old binding.
            gridRevision++;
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
        {
            queryBinding = null;
            gridRevision++;
        }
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
            var result = context.ReadQuery(binding.Database, binding.Query, skipBusy, span, binding.Editing,
                binding.Editing is null ? null : binding.Connection);
            if (result is null) return false;
            binding.LastRefresh = Stopwatch.GetTimestamp();
            lock (TreeGate)
                return ReferenceEquals(queryBinding, binding) && ApplyQueryResult(binding, result, span);
        }
        finally { Monitor.Exit(binding.RefreshGate); }
    }

    // Validate and replace collection contents and headings together. Snapshot
    // versions are unchanged when the rendered values did not change.
    private bool ApplyQueryResult(QueryBinding binding, UiQueryResult result, SourceSpan span)
    {
        CsvTable display = result.Display;
        bool changed;
        if (Kind == "DataGrid")
        {
            ValidateGridData(binding.Headings, display, span);
            changed = !columns.SequenceEqual(binding.Headings) || !SameTable(data, display) ||
                binding.Editing is not null && !SameDatabaseRows(binding.RawRows, result.Rows);
            if (changed)
            {
                columns = binding.Headings;
                data = display;
                gridRevision++;
            }
            if (binding.Editing is not null)
                binding.RawRows = result.Rows;
        }
        else
        {
            string[] choices = display.SnapshotRows().Select(row => row[0]).ToArray();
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

    internal BasicUiEvent ProposeEdit(long rowIndex, long columnIndex, string proposed, SourceSpan span, long? revision = null)
    {
        lock (TreeGate)
        {
            var binding = queryBinding;
            if (binding?.Editing is null)
                throw new BasicException(span, "The DataGrid does not have an editable database binding.");
            if (revision.HasValue && revision.Value != gridRevision)
                throw new BasicException(span, "The DataGrid changed while editing. Refresh and try again.");
            if (!enabled || !visible)
                throw new BasicException(span, "The DataGrid is disabled or hidden.");
            if (rowIndex < 0 || rowIndex >= binding.RawRows.Count || columnIndex < 0 || columnIndex >= binding.Headings.Length)
                throw new BasicException(span, "DataGrid edit row or column is out of range.");
            int row = (int)rowIndex;
            int column = (int)columnIndex;
            var edit = binding.Editing.CreateEdit(binding.RawRows[row], column, proposed, span);
            return new BasicUiEvent("CellEdit", this, proposed, false, selectedIndex, row, column,
                data!.Cell(row, column, span), edit);
        }
    }

    internal bool CommitEdit(BasicUiEvent item, DatabaseValue? overrideValue, IUiBindingContext context, SourceSpan span)
    {
        QueryBinding binding;
        DatabaseUiEdit edit;
        lock (TreeGate)
        {
            if (!ReferenceEquals(item.Target, this) || item.DatabaseEdit is not { } proposal ||
                queryBinding is not { Editing: not null } active || !ReferenceEquals(active.Editing, proposal.Binding))
                throw new BasicException(span, "CommitEdit requires a CellEdit event from the current editable binding on this DataGrid.");
            binding = active;
            edit = proposal;
        }
        // The event retains the original database identity and typed value.
        // Never refresh the UI or publish a snapshot during a database transaction.
        return context.CommitDatabaseUiEdit(binding.Database, binding.Connection!, edit, overrideValue, span);
    }

    private static bool SameDatabaseRows(IReadOnlyList<DatabaseRow> left, IReadOnlyList<DatabaseRow> right) =>
        left.Count == right.Count && left.Zip(right).All(pair =>
            pair.First.Values.Count == pair.Second.Values.Count && pair.First.Values.Zip(pair.Second.Values).All(cells =>
                DatabaseUiEditBinding.ValuesEqual(cells.First, cells.Second)));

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
