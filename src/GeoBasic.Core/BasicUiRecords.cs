namespace GeoBasic.Core;

// A row proposal is inert until explicitly committed. It retains a binding
// identity, the original row (for optimistic deletion), and the selected
// master's typed foreign-key values for a related insert.
internal sealed record DatabaseUiRecordProposal(object Token, DatabaseRecordAction Action, DatabaseRow? Row,
    IReadOnlyDictionary<string, DatabaseValue> FixedValues);

internal sealed partial class BasicUiElement
{
    private sealed record DetailLink(BasicUiElement Master, QueryBinding MasterBinding, int[] MasterIndices,
        string[] DetailColumns, string[] InsertColumns);

    internal void BindDetail(BasicUiElement master, string[] masterColumns, string[] detailColumns,
        IUiBindingContext context, SourceSpan span)
    {
        QueryBinding binding;
        DetailLink link;
        DatabaseValue[]? masterValues;
        object originalToken;
        lock (TreeGate)
        {
            if (queryBinding is not { } detail || master.queryBinding is not { } parent || !master.IsSelectionControl)
                throw new BasicException(span, "BindDetail requires two database-bound collection controls.");
            if (!ReferenceEquals(TreeRoot(), master.TreeRoot()) || !ReferenceEquals(detail.Database, parent.Database) ||
                !ReferenceEquals(detail.Connection, parent.Connection))
                throw new BasicException(span, "Master and detail must belong to the same UI tree and database connection.");
            for (BasicUiElement? current = master; current is not null; current = current.queryBinding?.Detail?.Master)
                if (ReferenceEquals(current, this)) throw new BasicException(span, "Database detail bindings cannot contain a cycle.");
            if (masterColumns.Length == 0 || masterColumns.Length != detailColumns.Length)
                throw new BasicException(span, "BindDetail requires equally sized, nonempty master and detail column lists.");
            if (detail.Query.SetOperations.Count != 0)
                throw new BasicException(span, "A compound query cannot be used as a database detail binding.");
            if (masterColumns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != masterColumns.Length ||
                detailColumns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != detailColumns.Length)
                throw new BasicException(span, "BindDetail relationship columns must be distinct.");

            var indices = masterColumns.Select(name => Array.FindIndex(parent.Headings, heading =>
                heading.Equals(name, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (indices.Any(index => index < 0))
                throw new BasicException(span, "A BindDetail master column is not in the query projection.");
            var outputs = new List<string>();
            try
            {
                foreach (string column in detailColumns)
                {
                    var reference = detail.Query.Reference(column);
                    if (detail.Editing is null) continue;
                    int index = detail.Query.Projections.ToList().FindIndex(projection => projection.Expression is null &&
                        SameReference(reference, detail.Query.Reference(projection.Column)));
                    if (index < 0)
                        throw new BasicException(span, "An editable detail must project each relationship column.");
                    string output = detail.Headings[index];
                    if (!detail.Editing.IsInsertableOutput(output))
                        throw new BasicException(span, "An editable detail relationship cannot use an identity key.");
                    if (outputs.Contains(output, StringComparer.OrdinalIgnoreCase))
                        throw new BasicException(span, "BindDetail relationship columns must be distinct.");
                    outputs.Add(output);
                }
            }
            catch (Exception error) when (error is not BasicException)
            {
                throw new BasicException(span, $"Database detail binding: {error.Message}");
            }
            binding = detail;
            originalToken = binding.RecordToken;
            link = new DetailLink(master, parent, indices, detailColumns.ToArray(), outputs.ToArray());
            masterValues = CurrentDetailValues(link);
        }

        // Even without a selected parent, validate the relationship column
        // references through the provider before installing the link.
        ValidateRelationshipIdentity(binding, link, span);
        var query = binding.Query;
        for (int i = 0; i < detailColumns.Length; i++)
            query = query.Where(detailColumns[i], "=", masterValues?[i] ?? new DatabaseValue(null));
        if (masterValues is null) query = query.Limit(0);
        var result = context.ReadQuery(binding.Database, query, false, span, binding.Editing, binding.Connection)!;
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            if (!ReferenceEquals(queryBinding, binding) || !ReferenceEquals(binding.RecordToken, originalToken) ||
                !ReferenceEquals(master.queryBinding, link.MasterBinding) ||
                !EqualDetailValues(masterValues, CurrentDetailValues(link)) || !ReferenceEquals(TreeRoot(), master.TreeRoot()))
                throw new BasicException(span, "The master or detail changed while establishing the relationship. Try again.");
            for (BasicUiElement? current = master; current is not null; current = current.queryBinding?.Detail?.Master)
                if (ReferenceEquals(current, this)) throw new BasicException(span, "Database detail bindings cannot contain a cycle.");
            binding.Detail = link;
            binding.AppliedDetailValues = masterValues;
            binding.DetailApplied = true;
            binding.RecordToken = new object();
            binding.LastRefresh = System.Diagnostics.Stopwatch.GetTimestamp();
            selectedIndex = -1;
            gridRevision++;
            ApplyQueryResult(binding, result, span);
            InvalidateDetailConsumers();
            TreeRoot().RefreshRecordForms(span);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    private static bool SameReference((string? Alias, string Name) left, (string? Alias, string Name) right) =>
        string.Equals(left.Alias, right.Alias, StringComparison.OrdinalIgnoreCase) &&
        left.Name.Equals(right.Name, StringComparison.OrdinalIgnoreCase);

    // Case-sensitive providers can have two physical columns that differ
    // only by case. A proposed relationship filter and its insert field must
    // resolve to the same real column, even when aliases use case-insensitive
    // GeoBasic output names.
    private static void ValidateRelationshipIdentity(QueryBinding binding, DetailLink link, SourceSpan span)
    {
        if (binding.Editing is not { } plan) return;
        if (Monitor.IsEntered(binding.Database.Gate) || !Monitor.TryEnter(binding.Database.Gate))
            throw new BasicException(span, "The database connection is busy with another operation.");
        try
        {
            var connection = binding.Database.Connection;
            if (!ReferenceEquals(connection, binding.Connection) || connection.TransactionState != DatabaseTransactionState.Inactive)
                throw new BasicException(span, "Database detail bindings require the original open connection with no active transaction.");
            var physical = connection.Columns(binding.Query.Table);
            for (int i = 0; i < link.DetailColumns.Length; i++)
            {
                var reference = binding.Query.Reference(link.DetailColumns[i]);
                var projected = plan.ColumnForOutput(link.InsertColumns[i], span);
                if (!DatabaseQuery.ResolveIdentifier(reference.Name, physical).Equals(
                    DatabaseQuery.ResolveIdentifier(projected.Name, physical), StringComparison.Ordinal))
                    throw new BasicException(span, "The relationship filter and inserted foreign-key column refer to different physical columns.");
            }
        }
        catch (Exception error) when (error is not BasicException && error is not OperationCanceledException)
        {
            throw new BasicException(span, $"Database detail binding: {error.Message}");
        }
        finally { Monitor.Exit(binding.Database.Gate); }
    }

    private BasicUiElement TreeRoot()
    {
        BasicUiElement root = this;
        while (root.Parent is not null) root = root.Parent;
        return root;
    }

    private bool HasDetailConsumers() => TreeRoot().Descendants().Any(element =>
        ReferenceEquals(element.queryBinding?.Detail?.Master, this));

    private int[] MasterSelectionColumns(QueryBinding binding) => TreeRoot().Descendants()
        .Select(element => element.queryBinding?.Detail)
        .Where(link => link is not null && ReferenceEquals(link.Master, this) && ReferenceEquals(link.MasterBinding, binding))
        .SelectMany(link => link!.MasterIndices).Distinct().ToArray();

    private DatabaseValue[]? CurrentDetailValues(DetailLink link)
    {
        var master = link.Master;
        if (!ReferenceEquals(master.TreeRoot(), TreeRoot()) || !ReferenceEquals(master.queryBinding, link.MasterBinding) ||
            master.selectedIndex < 0 || master.selectedIndex >= link.MasterBinding.RawRows.Count)
            return null;
        var row = link.MasterBinding.RawRows[master.selectedIndex];
        var values = link.MasterIndices.Select(index => row.Values[index]).ToArray();
        return values.Any(value => value.Kind == "Null") ? null : values;
    }

    private static bool EqualDetailValues(DatabaseValue[]? left, DatabaseValue[]? right) =>
        left is null || right is null ? left is null && right is null : left.Length == right.Length &&
        left.Zip(right).All(values => DatabaseUiEditBinding.ValuesEqual(values.First, values.Second));

    private static bool IsRelationshipField(QueryBinding binding, string output) =>
        binding.Detail?.InsertColumns.Contains(output, StringComparer.OrdinalIgnoreCase) == true;

    private void RequireCurrentDetail(QueryBinding binding, SourceSpan span)
    {
        if (binding.Detail is not { } detail) return;
        var selected = CurrentDetailValues(detail);
        if (selected is null)
            throw new BasicException(span, "Select a master record before editing its detail records.");
        if (!binding.DetailApplied || !EqualDetailValues(binding.AppliedDetailValues, selected))
            throw new BasicException(span, "The selected master record changed. Refresh the detail before editing.");
    }

    // A programmatic selection setter cannot perform database I/O. Empty
    // related displays immediately, then the regular UI refresh loads the new
    // selection. Never leave stale rows looking like the new parent's rows.
    private void InvalidateDetailConsumers()
    {
        foreach (var child in TreeRoot().Descendants().Where(element => ReferenceEquals(element.queryBinding?.Detail?.Master, this)))
        {
            var binding = child.queryBinding!;
            if (binding.DetailApplied && EqualDetailValues(binding.AppliedDetailValues, child.CurrentDetailValues(binding.Detail!)))
                continue;
            binding.DetailApplied = false;
            binding.AppliedDetailValues = null;
            binding.RawRows = [];
            if (child.Kind == "DataGrid") child.data = CsvTable.Create(binding.Headings.Length, default);
            else child.items = [];
            child.selectedIndex = -1;
            child.gridRevision++;
            child.InvalidateDetailConsumers();
        }
    }

    private QueryBinding CheckRecordGrid(long? revision, SourceSpan span)
    {
        if (queryBinding is not { Editing: not null } binding || Kind != "DataGrid")
            throw new BasicException(span, "The DataGrid does not have an editable database binding.");
        if (revision.HasValue && revision.Value != gridRevision)
            throw new BasicException(span, "The DataGrid changed while editing. Refresh and try again.");
        if (revision.HasValue && (!enabled || !visible))
            throw new BasicException(span, "The DataGrid is disabled or hidden.");
        RequireCurrentDetail(binding, span);
        return binding;
    }

    internal BasicUiEvent ProposeInsert(SourceSpan span, long? revision = null)
    {
        lock (TreeGate)
        {
            var binding = CheckRecordGrid(revision, span);
            var fixedValues = new Dictionary<string, DatabaseValue>(StringComparer.OrdinalIgnoreCase);
            if (binding.Detail is { } detail)
            {
                var values = CurrentDetailValues(detail)!;
                for (int i = 0; i < detail.InsertColumns.Length; i++)
                    fixedValues.Add(detail.InsertColumns[i], binding.Editing!.NormalizeOutputReadValue(detail.InsertColumns[i], values[i], span));
            }
            return new BasicUiEvent("RowInsert", this, string.Empty, false, selectedIndex,
                recordProposal: new DatabaseUiRecordProposal(binding.RecordToken, DatabaseRecordAction.Insert, null, fixedValues));
        }
    }

    internal BasicUiEvent ProposeDelete(long rowIndex, SourceSpan span, long? revision = null)
    {
        lock (TreeGate)
        {
            var binding = CheckRecordGrid(revision, span);
            if (rowIndex < 0 || rowIndex >= binding.RawRows.Count)
                throw new BasicException(span, "DataGrid delete row is out of range.");
            return new BasicUiEvent("RowDelete", this, string.Empty, false, selectedIndex, (int)rowIndex,
                recordProposal: new DatabaseUiRecordProposal(binding.RecordToken, DatabaseRecordAction.Delete,
                    binding.RawRows[(int)rowIndex], new Dictionary<string, DatabaseValue>()));
        }
    }

    private DatabaseUiRecordProposal CheckRecordProposal(BasicUiEvent item, DatabaseRecordAction action, SourceSpan span)
    {
        if (!ReferenceEquals(item.Target, this) || item.DatabaseRecord is not { } proposal || proposal.Action != action ||
            queryBinding is not { Editing: not null } binding || !ReferenceEquals(binding.RecordToken, proposal.Token))
            throw new BasicException(span, "The record proposal does not belong to the current editable DataGrid binding.");
        return proposal;
    }

    private static Dictionary<string, DatabaseValue> MergeInsertValues(IReadOnlyDictionary<string, DatabaseValue> inputs,
        DatabaseUiRecordProposal proposal, DatabaseUiEditBinding plan, SourceSpan span)
    {
        var values = new Dictionary<string, DatabaseValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in inputs)
        {
            if (!values.TryAdd(name, value))
                throw new BasicException(span, "An inserted output column is supplied more than once.");
        }
        foreach (var (name, value) in proposal.FixedValues)
        {
            if (values.TryGetValue(name, out var existing) && !DatabaseUiEditBinding.ValuesEqual(value,
                plan.NormalizeOutputReadValue(name, existing, span)))
                throw new BasicException(span, $"The selected master supplies relationship column '{name}'.");
            values[name] = value;
        }
        return values;
    }

    internal bool InsertRecord(BasicUiEvent item, IReadOnlyDictionary<string, DatabaseValue> values,
        IUiBindingContext context, SourceSpan span)
    {
        QueryBinding binding;
        DatabaseUiRecordProposal proposal;
        lock (TreeGate)
        {
            proposal = CheckRecordProposal(item, DatabaseRecordAction.Insert, span);
            binding = queryBinding!;
        }
        return context.CommitDatabaseUiRecord(binding.Database, binding.Connection!, binding.Editing!, null,
            DatabaseRecordAction.Insert, MergeInsertValues(values, proposal, binding.Editing!, span), span);
    }

    internal bool DeleteRecord(BasicUiEvent item, IUiBindingContext context, SourceSpan span)
    {
        QueryBinding binding;
        DatabaseUiRecordProposal proposal;
        lock (TreeGate)
        {
            proposal = CheckRecordProposal(item, DatabaseRecordAction.Delete, span);
            binding = queryBinding!;
        }
        return context.CommitDatabaseUiRecord(binding.Database, binding.Connection!, binding.Editing!, proposal.Row,
            DatabaseRecordAction.Delete, new Dictionary<string, DatabaseValue>(), span);
    }
}
