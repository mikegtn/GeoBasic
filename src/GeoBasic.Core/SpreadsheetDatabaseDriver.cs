using System.Globalization;
using System.Text;

namespace GeoBasic.Core;

/// <summary>Opens a workbook and builds an isolated query snapshot.</summary>
internal sealed class SpreadsheetDatabaseDriver : IDatabaseDriver
{
    private const int MaxViewColumns = 1_998;
    private const long MaxTitleCharacters = 64L * 1024 * 1024;
    internal const string SheetTable = "_Sheets";
    private static readonly IReadOnlyDictionary<string, DatabaseValue> NoParameters = new Dictionary<string, DatabaseValue>();

    public IDatabaseConnection Open(string source)
    {
        SpreadsheetSource options = SpreadsheetSource.Parse(source);
        return SpreadsheetDatabaseConnection.Open(options);
    }

    internal static WorkbookSnapshot BuildSnapshot(IReadOnlyList<SpreadsheetSheet> sheets, SpreadsheetSource options)
    {
        var snapshot = new SqliteDatabaseDriver().Open(":memory:");
        try
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SheetTable };
            var views = sheets.Select(sheet => CreateView(sheet, options, used)).ToArray();
            snapshot.ExecuteSql($"CREATE TABLE {Quote(SheetTable)} (\"Name\" TEXT, \"TableName\" TEXT, \"CellsTableName\" TEXT)", NoParameters);
            foreach (var view in views)
            {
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
            foreach (var view in views) Populate(snapshot, view, options, ref titleCharacters);
            snapshot.CommitTransaction();
            return new WorkbookSnapshot(snapshot, views);
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    internal sealed record WorkbookSnapshot(IDatabaseConnection Connection, IReadOnlyList<SheetView> Views) : IDisposable
    {
        public void Dispose() => Connection.Dispose();
    }

    internal sealed record SheetView(SpreadsheetSheet Sheet, string Table, string CellsTable,
        IReadOnlyDictionary<int, string> Columns, IReadOnlyDictionary<int, string?> Titles);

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

    private static void Populate(IDatabaseConnection snapshot, SheetView view, SpreadsheetSource options, ref long titleCharacters)
    {
        snapshot.Insert(SheetTable, new Dictionary<string, DatabaseValue>
        {
            ["Name"] = new(view.Sheet.Name),
            ["TableName"] = new(view.Table),
            ["CellsTableName"] = new(view.CellsTable)
        });
        foreach (var row in view.Sheet.Cells.GroupBy(cell => cell.Row).OrderBy(group => group.Key))
        {
            var fields = row.ToDictionary(cell => cell.Column, cell => cell.Value);
            string? title = fields.TryGetValue(options.TitleColumn, out SpreadsheetValue? heading) ? Title(heading.Value) : null;
            // Titles are repeated across the cell view. Bound that derived data
            // as well as the original workbook values.
            titleCharacters += (long)(title?.Length ?? 0) * (fields.Count + 1) +
                fields.Keys.Sum(column => (long)(view.Titles.GetValueOrDefault(column)?.Length ?? 0));
            if (titleCharacters > MaxTitleCharacters)
                throw new InvalidOperationException("Spreadsheet row and column titles exceed the snapshot's text size limit.");
            if (row.Key > options.HeaderRow)
            {
                var values = new Dictionary<string, DatabaseValue>
                {
                    ["_Row"] = new((long)row.Key),
                    ["_RowTitle"] = new(title)
                };
                foreach (var field in fields)
                    values.Add(view.Columns[field.Key], field.Value.Value);
                snapshot.Insert(view.Table, values);
            }
            foreach (var field in fields)
            {
                int column = field.Key;
                var cell = field.Value;
                snapshot.Insert(view.CellsTable, new Dictionary<string, DatabaseValue>
                {
                    ["Address"] = new(SpreadsheetCoordinates.Address(row.Key, column)),
                    ["Row"] = new((long)row.Key),
                    ["Column"] = new(SpreadsheetCoordinates.ColumnName(column)),
                    ["Value"] = cell.Value,
                    ["Kind"] = new(cell.Kind),
                    ["Formula"] = new(cell.Formula),
                    ["RowTitle"] = new(title),
                    ["ColumnTitle"] = new(view.Titles.GetValueOrDefault(column))
                });
            }
        }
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
