using System.Globalization;

namespace GeoBasic.Core;

// Editing requires stronger guarantees than ordinary CRUD: prove the key in
// the real database, and hold a write-compatible row lock while checking and
// modifying the row. Drivers without these guarantees can still bind queries.
/// <summary>Optional driver capability for transaction-safe editable UI query bindings.</summary>
public interface IDatabaseUiEditConnection
{
    /// <summary>Returns the actual native primary-key column names of a writable physical table.</summary>
    IReadOnlyList<string> EditablePrimaryKey(string table);
    /// <summary>Reads the key-filtered rows in the active transaction, holding a write-compatible lock until transaction completion.</summary>
    IReadOnlyList<DatabaseRow> SelectForEdit(DatabaseQuery query);
}

internal sealed class DatabaseUiEditBinding
{
    private readonly DatabaseColumn[] columns;
    private readonly int[] keyIndices;
    private readonly string[] headings;
    private readonly HashSet<int> editable;

    internal DatabaseUiEditBinding(DatabaseQuery query, DatabaseTable schema,
        IReadOnlyList<string> editableColumns, SourceSpan span)
    {
        Query = query;
        Schema = schema;
        try
        {
            schema.ValidateDefinition();
            query.ValidateRead();
            if (!query.Table.Equals(schema.Name, StringComparison.OrdinalIgnoreCase) ||
                query.Joins.Count != 0 || query.CommonTables.Count != 0 || query.SetOperations.Count != 0 ||
                query.IsGrouped || query.HavingFilters.Count != 0 ||
                query.ExpressionFilters.Any(expression => expression.ContainsSubquery) ||
                query.Projections.Count == 0 || query.Projections.Any(projection => projection.Expression is not null) ||
                query.Orders.Any(order => order.Expression?.ContainsSubquery == true) || query.RequiresAnalyticQuerySupport)
                throw new InvalidOperationException("An editable query requires explicit columns from one physical DBTable.");
            if (schema.PrimaryKeyColumns.Count == 0)
                throw new InvalidOperationException("An editable DBTable must declare a primary key.");

            headings = query.OutputColumns.ToArray();
            columns = query.Projections.Select(projection => schema.FindColumn(query.Reference(projection.Column).Name)).ToArray();
            if (columns.Select(column => column.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Length)
                throw new InvalidOperationException("An editable query cannot project a physical column more than once.");

            keyIndices = schema.PrimaryKeyColumns.Select(key => Array.FindIndex(columns,
                column => column.Name.Equals(key, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (keyIndices.Any(index => index < 0))
                throw new InvalidOperationException("An editable query must project every primary-key column.");
            if (editableColumns.Count == 0)
                throw new InvalidOperationException("An editable query must declare at least one editable output column.");
            editable = [];
            foreach (string name in editableColumns)
            {
                int index = Array.FindIndex(headings, heading => heading.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    throw new InvalidOperationException($"Editable output column '{name}' is not projected.");
                if (keyIndices.Contains(index) || columns[index].IsIdentity)
                    throw new InvalidOperationException($"Primary-key and identity columns cannot be edited ('{name}').");
                if (!editable.Add(index))
                    throw new InvalidOperationException($"Editable output column '{name}' is listed more than once.");
            }
            EditableColumns = Array.AsReadOnly(editable.Order().ToArray());
        }
        catch (Exception error) when (error is not BasicException)
        {
            throw new BasicException(span, $"Editable query: {error.Message}");
        }
    }

    internal DatabaseQuery Query { get; }
    internal DatabaseTable Schema { get; }
    internal IReadOnlyList<int> EditableColumns { get; }

    internal IDatabaseUiEditConnection ValidateConnection(IDatabaseConnection connection, SourceSpan span)
    {
        if (connection is not IDatabaseUiEditConnection editor || !connection.SupportsTransactions || !connection.SupportsSavepoints)
            throw new BasicException(span, "Editable queries require a database driver with verified primary keys, transactions and savepoints.");
        try
        {
            if (!Schema.Name.Equals(Query.Table, StringComparison.Ordinal))
            {
                var tables = connection.Tables();
                string schemaTable = DatabaseQuery.ResolveIdentifier(Schema.Name, tables);
                string queryTable = DatabaseQuery.ResolveIdentifier(Query.Table, tables);
                if (!schemaTable.Equals(queryTable, StringComparison.Ordinal))
                    throw new BasicException(span, "The editable query and DBTable definition name different physical tables.");
            }
            var keys = editor.EditablePrimaryKey(Query.Table);
            var physical = connection.Columns(Query.Table);
            var resolved = columns.Select(column => DatabaseQuery.ResolveIdentifier(column.Name, physical)).ToArray();
            var projected = Query.Projections.Select(projection =>
                DatabaseQuery.ResolveIdentifier(Query.Reference(projection.Column).Name, physical));
            // Some servers allow both "id" and "ID" in the same table. Resolve
            // the schema and projection independently using the driver's exact
            // name preference, and require identical native column identities.
            if (!resolved.SequenceEqual(projected, StringComparer.Ordinal))
                throw new BasicException(span, "The editable query projects different physical columns from its DBTable definition.");
            if (keys.Count != keyIndices.Length ||
                !new HashSet<string>(keys, StringComparer.Ordinal).SetEquals(keyIndices.Select(index => resolved[index])))
                throw new BasicException(span, $"The declared primary key of '{Schema.Name}' does not match its database primary key.");
            return editor;
        }
        catch (Exception error) when (error is not BasicException && error is not OperationCanceledException)
        {
            throw new BasicException(span, $"Editable query: {error.Message}");
        }
    }

    internal void ValidateRows(IReadOnlyList<DatabaseRow> rows, SourceSpan span)
    {
        var keys = new HashSet<DatabaseValue[]>(KeyComparer.Instance);
        foreach (var row in rows)
        {
            ValidateColumns(row, span);
            var values = columns.Select((column, index) => NormalizeRead(column, row.Values[index], span)).ToArray();
            if (!keys.Add(keyIndices.Select(index => values[index]).ToArray()))
                throw new BasicException(span, "Editable query results contain duplicate primary keys.");
        }
    }

    private void ValidateColumns(DatabaseRow row, SourceSpan span)
    {
        if (!row.Columns.SequenceEqual(headings, StringComparer.OrdinalIgnoreCase))
            throw new BasicException(span, "Editable query result columns do not match their projections.");
    }

    internal DatabaseUiEdit CreateEdit(DatabaseRow row, int columnIndex, string text, SourceSpan span)
    {
        ValidateColumns(row, span);
        if (!editable.Contains(columnIndex))
            throw new BasicException(span, "This DataGrid cell is read-only.");
        if (text.Contains('\0'))
            throw new BasicException(span, "An edited cell cannot contain NUL characters.");
        return new DatabaseUiEdit(this, row, columnIndex, headings[columnIndex],
            NormalizeRead(columns[columnIndex], row.Values[columnIndex], span), text);
    }

    internal DatabaseValue ProposedValue(DatabaseUiEdit edit, DatabaseValue? overrideValue, SourceSpan span) =>
        overrideValue is null
            ? Parse(columns[edit.ColumnIndex], edit.Text, span)
            : Normalize(columns[edit.ColumnIndex], overrideValue, fromDatabase: false, span);

    internal DatabaseQuery KeyQuery(DatabaseUiEdit edit)
    {
        var query = new DatabaseQuery(Query.Table);
        foreach (int index in keyIndices)
            query = query.Where(columns[index].Name, "=", edit.Row.Values[index]);
        return query;
    }

    internal DatabaseQuery RowQuery(DatabaseUiEdit edit) => KeyQuery(edit).Project(
        keyIndices.Select(index => columns[index].Name).Append(columns[edit.ColumnIndex].Name).ToArray());

    internal DatabaseQuery UpdateQuery(DatabaseUiEdit edit) =>
        KeyQuery(edit).Where(columns[edit.ColumnIndex].Name, "=", edit.Row.Values[edit.ColumnIndex]);

    internal string PhysicalColumn(DatabaseUiEdit edit) => columns[edit.ColumnIndex].Name;

    internal DatabaseValue ReadLockedValue(DatabaseUiEdit edit, IReadOnlyList<DatabaseRow> rows, SourceSpan span)
    {
        if (rows.Count != 1)
            throw new BasicException(span, "The edited database row has been deleted or its primary key is no longer unique.");
        var row = rows[0];
        var expected = keyIndices.Select(index => columns[index].Name).Append(columns[edit.ColumnIndex].Name);
        if (!row.Columns.SequenceEqual(expected, StringComparer.OrdinalIgnoreCase))
            throw new BasicException(span, "The database did not return the expected locked row.");
        for (int i = 0; i < keyIndices.Length; i++)
        {
            int index = keyIndices[i];
            var column = columns[index];
            if (!ValuesEqual(NormalizeRead(column, row.Values[i], span), NormalizeRead(column, edit.Row.Values[index], span)))
                throw new BasicException(span, "The edited database row's primary key has changed.");
        }
        return NormalizeRead(columns[edit.ColumnIndex], row.Values[^1], span);
    }

    private static DatabaseValue Parse(DatabaseColumn column, string text, SourceSpan span)
    {
        if (text.Length == 0 && column.Type != "String" && column.Nullable)
            return new DatabaseValue(null);
        object? value;
        switch (column.Type)
        {
            case "String": value = text; break;
            case "Integer" when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer):
                value = integer; break;
            case "Double" when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) &&
                double.IsFinite(number):
                value = number; break;
            case "Boolean" when bool.TryParse(text, out bool boolean):
                value = boolean; break;
            case "Boolean" when text is "0" or "1":
                value = text == "1"; break;
            case "DateTime" when DateTimeOffset.TryParseExact(text,
                ["O", "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date):
                value = date; break;
            case "Duration" when TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var duration):
                value = duration; break;
            case "Blob" when text.StartsWith("0x", StringComparison.OrdinalIgnoreCase):
                try { value = Convert.FromHexString(text[2..]); }
                catch (FormatException) { throw InvalidValue(column, span); }
                break;
            default: throw InvalidValue(column, span);
        }
        return Normalize(column, new DatabaseValue(value), fromDatabase: false, span);
    }

    private static DatabaseValue NormalizeRead(DatabaseColumn column, DatabaseValue value, SourceSpan span) =>
        Normalize(column, value, fromDatabase: true, span);

    private static DatabaseValue Normalize(DatabaseColumn column, DatabaseValue value, bool fromDatabase, SourceSpan span)
    {
        switch (column.Type, value.Value)
        {
            case (_, null) when column.Nullable: return value;
            case ("Integer", long): return value;
            case ("Double", double): return value;
            case ("Double", long integer) when ExactlyRepresentable(integer): return new DatabaseValue((double)integer);
            case ("Boolean", bool): return value;
            case ("Boolean", long integer) when fromDatabase && integer is 0 or 1: return new DatabaseValue(integer == 1);
            case ("String", string text) when text.Length <= column.Length && !text.Contains('\0'): return value;
            case ("DateTime", DateTimeOffset): return value;
            case ("DateTime", string text) when fromDatabase && DateTimeOffset.TryParseExact(text, "O",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date): return new DatabaseValue(date);
            case ("Duration", TimeSpan): return value;
            case ("Duration", string text) when fromDatabase && TimeSpan.TryParseExact(text, "c",
                CultureInfo.InvariantCulture, out var duration): return new DatabaseValue(duration);
            case ("Blob", byte[]): return value;
            default: throw InvalidValue(column, span);
        }
    }

    private static bool ExactlyRepresentable(long integer)
    {
        try { return checked((long)(double)integer) == integer; }
        catch (OverflowException) { return false; }
    }

    private static BasicException InvalidValue(DatabaseColumn column, SourceSpan span) =>
        new(span, $"Invalid value for database column '{column.Name}' ({column.Type}" +
            (column.Length is long length ? $" up to {length} characters" : "") +
            (column.Nullable ? ", nullable)." : ", required)."));

    internal static bool ValuesEqual(DatabaseValue left, DatabaseValue right) =>
        left.Value is byte[] bytes ? right.Value is byte[] other && bytes.SequenceEqual(other) :
            Equals(left.Value, right.Value);

    private sealed class KeyComparer : IEqualityComparer<DatabaseValue[]>
    {
        internal static KeyComparer Instance { get; } = new();
        public bool Equals(DatabaseValue[]? left, DatabaseValue[]? right) =>
            left is not null && right is not null && left.SequenceEqual(right, ValueComparer.Instance);
        public int GetHashCode(DatabaseValue[] key)
        {
            var hash = new HashCode();
            foreach (var value in key) hash.Add(value, ValueComparer.Instance);
            return hash.ToHashCode();
        }
    }

    private sealed class ValueComparer : IEqualityComparer<DatabaseValue>
    {
        internal static ValueComparer Instance { get; } = new();
        public bool Equals(DatabaseValue? left, DatabaseValue? right) =>
            left is not null && right is not null && ValuesEqual(left, right);
        public int GetHashCode(DatabaseValue value)
        {
            if (value.Value is not byte[] bytes)
                return value.Value?.GetHashCode() ?? 0;
            var hash = new HashCode();
            foreach (byte item in bytes) hash.Add(item);
            return hash.ToHashCode();
        }
    }
}

internal sealed record DatabaseUiEdit(DatabaseUiEditBinding Binding, DatabaseRow Row,
    int ColumnIndex, string ColumnName, DatabaseValue OldValue, string Text);
