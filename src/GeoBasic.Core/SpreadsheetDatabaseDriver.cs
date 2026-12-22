using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Opens a workbook and builds an isolated query snapshot.</summary>
internal sealed class SpreadsheetDatabaseDriver : IDatabaseDriver
{
    internal const int MaxViewColumns = 1_998;
    private const long MaxTitleCharacters = 64L * 1024 * 1024;
    internal const string SheetTable = "_Sheets";
    private static readonly IReadOnlyDictionary<string, DatabaseValue> NoParameters = new Dictionary<string, DatabaseValue>();

    public IDatabaseConnection Open(string source)
    {
        SpreadsheetSource options = SpreadsheetSource.Parse(source);
        return SpreadsheetDatabaseConnection.Open(options);
    }

    internal static WorkbookSnapshot BuildSnapshot(IReadOnlyList<SpreadsheetSheet> sheets, SpreadsheetSource options,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = new SqliteDatabaseDriver().Open(":memory:");
        try
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SheetTable };
            var views = sheets.Select(sheet => CreateView(sheet, options, used)).ToArray();
            snapshot.ExecuteSql($"CREATE TABLE {Quote(SheetTable)} (\"Name\" TEXT, \"TableName\" TEXT, \"CellsTableName\" TEXT)", NoParameters);
            foreach (var view in views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var columns = new[] { "\"_Row\" INTEGER PRIMARY KEY", "\"_RowTitle\" TEXT" }.Concat(view.Columns.Values.Select(Quote));
                snapshot.ExecuteSql($"CREATE TABLE {Quote(view.Table)} ({string.Join(", ", columns)})", NoParameters);
                snapshot.ExecuteSql($"""
                    CREATE TABLE {Quote(view.CellsTable)} (
                      "Address" TEXT PRIMARY KEY, "Row" INTEGER, "Column" TEXT, "Value", "Kind" TEXT,
                      "Formula" TEXT, "RowTitle" TEXT, "ColumnTitle" TEXT
                    )
                    """, NoParameters);
            }
            // All construction takes place on a private in-memory database.
            // Application code never receives the materialisation connection.
            snapshot.BeginTransaction();
            long titleCharacters = 0;
            foreach (var view in views) Populate(snapshot, view, options, ref titleCharacters, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            snapshot.CommitTransaction();
            var tables = snapshot.Tables();
            var columnsByTable = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [SheetTable] = Array.AsReadOnly(new[] { "Name", "TableName", "CellsTableName" })
            };
            var cellColumns = Array.AsReadOnly(new[] { "Address", "Row", "Column", "Value", "Kind", "Formula", "RowTitle", "ColumnTitle" });
            foreach (var view in views)
            {
                columnsByTable.Add(view.Table, Array.AsReadOnly(new[] { "_Row", "_RowTitle" }.Concat(view.Columns.Values).ToArray()));
                columnsByTable.Add(view.CellsTable, cellColumns);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new WorkbookSnapshot(snapshot, views, Array.AsReadOnly(tables.ToArray()), columnsByTable);
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    internal sealed record WorkbookSnapshot(IDatabaseConnection Connection, IReadOnlyList<SheetView> Views,
        IReadOnlyList<string> Tables, IReadOnlyDictionary<string, IReadOnlyList<string>> Columns) : IDisposable
    {
        public void Dispose() => Connection.Dispose();
    }

    internal sealed record SheetView(SpreadsheetSheet Sheet, string Table, string CellsTable,
        IReadOnlyDictionary<int, string> Columns, IReadOnlyDictionary<int, string?> Titles)
    {
        internal IReadOnlyDictionary<string, int> ColumnNumbers { get; } =
            Columns.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

        private HashSet<(int Row, int Column)>? arrayMembers;
        private HashSet<int>? arrayRows;

        internal bool IsArrayMember((int Row, int Column) position)
        {
            if (Sheet.ArrayFormulas.Count == 0) return false;
            if (arrayMembers is null)
            {
                arrayMembers = [];
                foreach (var group in Sheet.ArrayFormulas)
                    for (int row = group.Range.FirstRow; row <= group.Range.LastRow; row++)
                        for (int column = group.Range.FirstColumn; column <= group.Range.LastColumn; column++)
                            arrayMembers.Add((row, column));
            }
            return arrayMembers.Contains(position);
        }

        internal bool IsArrayRow(int row)
        {
            if (Sheet.ArrayFormulas.Count == 0) return false;
            if (arrayRows is null)
            {
                arrayRows = [];
                foreach (var group in Sheet.ArrayFormulas)
                    for (int member = group.Range.FirstRow; member <= group.Range.LastRow; member++)
                        arrayRows.Add(member);
            }
            return arrayRows.Contains(row);
        }
    }

    private static SheetView CreateView(SpreadsheetSheet sheet, SpreadsheetSource options, HashSet<string> used)
    {
        string basis = SafeName(sheet.Name, "Sheet");
        if (basis.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)) basis = "_" + basis;
        string name = basis;
        int number = 2;
        while (used.Contains(name) || used.Contains(name + "_Cells"))
            name = basis + "_" + (number++).ToString(CultureInfo.InvariantCulture);
        string cellTable = name + "_Cells";
        used.Add(name);
        used.Add(cellTable);

        var headers = sheet.Cells.Where(cell => cell.Row == options.HeaderRow)
            .ToDictionary(cell => cell.Column, cell => Title(cell.Value.Value));
        var observed = sheet.Cells.Where(cell => cell.Row >= options.HeaderRow).Select(cell => cell.Column)
            .Distinct().Order().ToArray();
        if (observed.Length > MaxViewColumns)
            throw new InvalidOperationException("A spreadsheet row table cannot exceed 1998 populated columns.");
        var columns = new Dictionary<int, string>();
        var columnNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "_Row", "_RowTitle" };
        foreach (int column in observed)
        {
            string label = SafeName(headers.GetValueOrDefault(column), SpreadsheetCoordinates.ColumnName(column));
            string unique = label;
            int suffix = 2;
            while (!columnNames.Add(unique)) unique = label + "_" + (suffix++).ToString(CultureInfo.InvariantCulture);
            columns.Add(column, unique);
        }
        return new(sheet, name, cellTable, columns, headers);
    }

    private static void Populate(IDatabaseConnection snapshot, SheetView view, SpreadsheetSource options,
        ref long titleCharacters, CancellationToken cancellationToken)
    {
        snapshot.Insert(SheetTable, new Dictionary<string, DatabaseValue>
        {
            ["Name"] = new(view.Sheet.Name),
            ["TableName"] = new(view.Table),
            ["CellsTableName"] = new(view.CellsTable)
        });
        var cellBatch = new List<IReadOnlyDictionary<string, DatabaseValue>>(512);
        var rowBatch = new List<IReadOnlyDictionary<string, DatabaseValue>>(512);
        var columnMetadata = new Dictionary<int, (string Name, DatabaseValue NameValue, DatabaseValue Title)>();
        var kinds = new Dictionary<string, DatabaseValue>(StringComparer.Ordinal);
        var noFormula = new DatabaseValue(null);
        int rowFields = 0;
        foreach (var row in view.Sheet.Cells.GroupBy(cell => cell.Row).OrderBy(group => group.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fields = row.ToDictionary(cell => cell.Column, cell => cell.Value);
            string? title = fields.TryGetValue(options.TitleColumn, out SpreadsheetValue? heading) ? Title(heading.Value) : null;
            // Titles are repeated across the cell view. Bound that derived data
            // as well as the original workbook values.
            titleCharacters += (long)(title?.Length ?? 0) * (fields.Count + 1) +
                fields.Keys.Sum(column => (long)(view.Titles.GetValueOrDefault(column)?.Length ?? 0));
            if (titleCharacters > MaxTitleCharacters)
                throw new InvalidOperationException("Spreadsheet row and column titles exceed the snapshot's text size limit.");
            // DatabaseValue is immutable; the row and cell views can share
            // their identical metadata across every member of a row or column.
            var rowNumber = new DatabaseValue((long)row.Key);
            var rowTitle = new DatabaseValue(title);
            if (row.Key > options.HeaderRow)
            {
                var values = new Dictionary<string, DatabaseValue>(fields.Count + 2)
                {
                    ["_Row"] = rowNumber,
                    ["_RowTitle"] = rowTitle
                };
                foreach (var field in fields)
                    values.Add(view.Columns[field.Key], field.Value.Value);
                rowBatch.Add(values);
                rowFields += values.Count;
                if (rowBatch.Count >= 512 || rowFields >= 4096)
                {
                    FlushBatch(snapshot, view.Table, rowBatch, cancellationToken);
                    rowFields = 0;
                }
            }
            string rowAddress = row.Key.ToString(CultureInfo.InvariantCulture);
            foreach (var field in fields)
            {
                int column = field.Key;
                var cell = field.Value;
                if (!columnMetadata.TryGetValue(column, out var metadata))
                {
                    string name = SpreadsheetCoordinates.ColumnName(column);
                    metadata = (name, new(name), new(view.Titles.GetValueOrDefault(column)));
                    columnMetadata.Add(column, metadata);
                }
                DatabaseValue kind;
                if (cell.Kind is null) kind = noFormula;
                else if (!kinds.TryGetValue(cell.Kind, out kind!))
                {
                    kind = new DatabaseValue(cell.Kind);
                    // Ordinary workbook kinds form a small fixed vocabulary.
                    if (kinds.Count < 16) kinds.Add(cell.Kind, kind);
                }
                cellBatch.Add(new Dictionary<string, DatabaseValue>(8)
                {
                    ["Address"] = new(metadata.Name + rowAddress),
                    ["Row"] = rowNumber,
                    ["Column"] = metadata.NameValue,
                    ["Value"] = cell.Value,
                    ["Kind"] = kind,
                    ["Formula"] = cell.Formula is null ? noFormula : new(cell.Formula),
                    ["RowTitle"] = rowTitle,
                    ["ColumnTitle"] = metadata.Title
                });
                if (cellBatch.Count >= 512) FlushBatch(snapshot, view.CellsTable, cellBatch, cancellationToken);
            }
        }
        FlushBatch(snapshot, view.Table, rowBatch, cancellationToken);
        FlushBatch(snapshot, view.CellsTable, cellBatch, cancellationToken);
    }

    private static void FlushBatch(IDatabaseConnection connection, string table,
        List<IReadOnlyDictionary<string, DatabaseValue>> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0) return;
        if (connection is IDatabaseBatchInsertConnection batch)
            batch.InsertMany(table, rows, cancellationToken);
        else
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                connection.Insert(table, row);
            }
        rows.Clear();
    }

    private static string? Title(DatabaseValue value) => value.Value switch
    {
        null => null,
        string text => text,
        IFormattable formatted => formatted.ToString(null, CultureInfo.InvariantCulture),
        object scalar => scalar.ToString()
    };

    private static string SafeName(string? original, string fallback)
    {
        if (string.IsNullOrWhiteSpace(original)) return fallback;
        var label = new StringBuilder();
        bool separator = false;
        foreach (char character in original.Trim())
        {
            if (char.IsLetterOrDigit(character) || character == '_')
            {
                if (separator) label.Append('_');
                label.Append(character);
                separator = false;
            }
            else separator = true;
            // Bound generated identifiers independently of retained workbook text.
            if (label.Length >= 128) break;
        }
        if (label.Length == 0) return fallback;
        if (char.IsDigit(label[0])) label.Insert(0, '_');
        return label.ToString();
    }

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
