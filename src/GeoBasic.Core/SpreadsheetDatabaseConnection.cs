using System.Security.Cryptography;
using System.Xml;
using SheetView = GeoBasic.Core.SpreadsheetDatabaseDriver.SheetView;
using WorkbookSnapshot = GeoBasic.Core.SpreadsheetDatabaseDriver.WorkbookSnapshot;

namespace GeoBasic.Core;

/// <summary>Workbook-specific calculation capability exposed to the language.</summary>
public interface ISpreadsheetDatabaseConnection
{
    void Recalculate();
}

/// <summary>Edits a private workbook model and replaces the source package only when committing.</summary>
internal sealed class SpreadsheetDatabaseConnection : IDatabaseConnection, IDatabaseUiEditConnection, ISpreadsheetDatabaseConnection
{
    private const int MaxCells = 500_000;
    private const int MaxCellText = 1_048_576;
    private const long MaxWorkbookText = 32L * 1024 * 1024;
    private static readonly object CommitGate = new();
    private readonly SpreadsheetSource options;
    private IReadOnlyList<SpreadsheetSheet> sheets;
    private IReadOnlyList<SpreadsheetSheet> persisted;
    private WorkbookSnapshot snapshot;
    private byte[] fingerprint;
    private Checkpoint? transaction;
    private bool dirty;
    private bool unknown;
    private bool disposed;
    private readonly List<(string Name, Checkpoint State)> savepoints = [];

    private sealed record Checkpoint(IReadOnlyList<SpreadsheetSheet> Sheets, bool Dirty);

    private SpreadsheetDatabaseConnection(SpreadsheetSource options, IReadOnlyList<SpreadsheetSheet> persisted,
        IReadOnlyList<SpreadsheetSheet> sheets, WorkbookSnapshot snapshot, byte[] fingerprint)
    {
        this.options = options;
        this.persisted = persisted;
        this.sheets = sheets;
        this.snapshot = snapshot;
        this.fingerprint = fingerprint;
    }

    internal static SpreadsheetDatabaseConnection Open(SpreadsheetSource options)
    {
        string absolutePath = Path.GetFullPath(options.Path);
        absolutePath = new FileInfo(absolutePath).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? absolutePath;
        options = options with { Path = absolutePath };
        IReadOnlyList<SpreadsheetSheet> original;
        byte[] initial;
        // Keep the package stable while both hashing and reading its content.
        lock (CommitGate)
        {
            using var file = File.Open(absolutePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            initial = SHA256.HashData(file);
            original = SpreadsheetWorkbookReader.Read(absolutePath);
            file.Position = 0;
            if (!CryptographicOperations.FixedTimeEquals(initial, SHA256.HashData(file)))
                throw WorkbookChanged();
        }
        var calculated = SpreadsheetFormulaEvaluator.Recalculate(original);
        ValidateWorkbook(calculated);
        var snapshot = SpreadsheetDatabaseDriver.BuildSnapshot(calculated, options);
        return new SpreadsheetDatabaseConnection(options, original, calculated, snapshot, initial);
    }

    public bool SupportsTransactions => true;
    public bool SupportsSavepoints => true;
    public bool SupportsReturning => true;
    public bool SupportsJoinedQueries => true;
    public bool SupportsAdvancedQueries => true;
    public bool SupportsAnalyticQueries => true;
    public DatabaseTransactionState TransactionState => unknown || disposed ? DatabaseTransactionState.Unknown :
        transaction is null ? DatabaseTransactionState.Inactive : DatabaseTransactionState.Active;

    private IDatabaseConnection QuerySnapshot
    {
        get
        {
            EnsureUsable();
            return snapshot.Connection;
        }
    }

    public IReadOnlyList<DatabaseRow> Select(DatabaseQuery query) => QuerySnapshot.Select(ResolveQuery(query));
    public long Count(DatabaseQuery query) => QuerySnapshot.Count(ResolveQuery(query, projectionRequired: false));
    public bool Exists(DatabaseQuery query) => QuerySnapshot.Exists(ResolveQuery(query, projectionRequired: false));
    public IReadOnlyList<string> Tables() => QuerySnapshot.Tables();
    public IReadOnlyList<string> Columns(string table) => QuerySnapshot.Columns(table);

    private DatabaseQuery ResolveQuery(DatabaseQuery query, bool projectionRequired = true)
    {
        // Resolve against the generated worksheet metadata before delegating
        // SQL. SQLite otherwise accepts some unknown quoted columns as string
        // literals, which would make a misspelled write predicate dangerous.
        query.ValidateRead(projectionRequired);
        var connection = QuerySnapshot;
        var tables = connection.Tables();
        var resolved = query.Resolve(name => DatabaseQuery.ResolveIdentifier(name, tables), _ => { }, connection.Columns);
        resolved.ValidateRead(projectionRequired);
        return resolved;
    }

    public void BeginTransaction()
    {
        EnsureUsable();
        if (transaction is not null) throw new InvalidOperationException("A spreadsheet transaction is already active.");
        transaction = Capture();
    }

    public void CommitTransaction()
    {
        EnsureActive();
        // Formula calculation on Open is in-memory only. Write the package if
        // this transaction explicitly edited data or requested recalculation.
        if (dirty && !SameWorkbook(persisted, sheets)) PersistWorkbook();
        transaction = null;
        savepoints.Clear();
        dirty = false;
    }

    private void PersistWorkbook()
    {
        string directory = Path.GetDirectoryName(options.Path)!;
        string temporary = Path.Combine(directory, $".geobasic-{Guid.NewGuid():N}{Path.GetExtension(options.Path)}");
        lock (CommitGate)
        {
            try
            {
                // A read handle that allows renaming but denies new write handles
                // prevents ordinary in-place external writes during publication.
                using var guard = File.Open(options.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (!CryptographicOperations.FixedTimeEquals(fingerprint, SHA256.HashData(guard)))
                    throw WorkbookChanged();
                SpreadsheetWorkbookWriter.Write(options.Path, temporary, persisted, sheets);
                byte[] candidate = HashFile(temporary);
                // Check the named path again in case an unrelated process
                // replaced the original directory entry during serialization.
                if (!CryptographicOperations.FixedTimeEquals(fingerprint, HashFile(options.Path)))
                    throw WorkbookChanged();
                ReplaceVerifiedPackage(temporary, candidate);
                fingerprint = candidate;
                persisted = sheets;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private void ReplaceVerifiedPackage(string temporary, byte[] candidate)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                // The complete ZIP resides beside its destination, so the
                // provider never truncates the user's file during a commit.
                File.Replace(temporary, options.Path, destinationBackupFileName: null);
                return;
            }
            catch (Exception error)
            {
                byte[] observed;
                try { observed = HashFile(options.Path); }
                catch { unknown = true; throw; }
                if (CryptographicOperations.FixedTimeEquals(candidate, observed)) return;
                if (!CryptographicOperations.FixedTimeEquals(fingerprint, observed))
                {
                    unknown = true;
                    throw;
                }
                // Windows scanners and indexers can transiently deny replacement.
                // Retry only a confirmed pre-publication failure, with both files
                // verified unchanged, and never retry an ambiguous outcome.
                if (attempt >= 3 || !RetryableReplacement(error) || !File.Exists(temporary) ||
                    !CryptographicOperations.FixedTimeEquals(candidate, HashFile(temporary))) throw;
                Thread.Sleep(40 * (attempt + 1));
                if (!CryptographicOperations.FixedTimeEquals(fingerprint, HashFile(options.Path)))
                    throw WorkbookChanged();
                if (!File.Exists(temporary) || !CryptographicOperations.FixedTimeEquals(candidate, HashFile(temporary)))
                    throw new InvalidOperationException("The staged spreadsheet package changed before replacement.");
            }
        }
    }

    private static bool RetryableReplacement(Exception error) => OperatingSystem.IsWindows() && error is IOException &&
        (error.HResult & 0xffff) is 32 or 33 or 1175; // sharing violation, lock violation, unable to remove replaced file

    private static byte[] HashFile(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return SHA256.HashData(stream);
    }

    private static InvalidOperationException WorkbookChanged() => new(
        "The spreadsheet file changed after it was opened. Reopen the database before writing.");

    public void RollbackTransaction()
    {
        EnsureUsable();
        if (transaction is null) return;
        Restore(transaction);
        transaction = null;
        savepoints.Clear();
    }

    public void Savepoint(string name)
    {
        EnsureActive();
        ValidateSavepointName(name);
        savepoints.Add((name, Capture()));
    }

    public void RollbackToSavepoint(string name)
    {
        int index = FindSavepoint(name);
        Restore(savepoints[index].State);
        savepoints.RemoveRange(index + 1, savepoints.Count - index - 1);
    }

    public void ReleaseSavepoint(string name)
    {
        int index = FindSavepoint(name);
        savepoints.RemoveRange(index, savepoints.Count - index);
    }

    private int FindSavepoint(string name)
    {
        EnsureActive();
        ValidateSavepointName(name);
        int index = savepoints.FindLastIndex(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : throw new InvalidOperationException($"Spreadsheet savepoint '{name}' was not found.");
    }

    private static void ValidateSavepointName(string name)
    {
        DatabaseQuery.ValidateIdentifier(name);
        if (name.Contains('.')) throw new InvalidOperationException("Invalid spreadsheet savepoint name.");
    }

    private Checkpoint Capture() => new(sheets, dirty);

    private void Restore(Checkpoint original)
    {
        if (!ReferenceEquals(original.Sheets, sheets)) InstallSnapshot(original.Sheets);
        dirty = original.Dirty;
    }

    // Ordinary single commands are auto-committed. Within a transaction, a
    // failed command restores its own pre-command state without discarding
    // successful earlier commands or the user's savepoints.
    private T Write<T>(Func<T> operation)
    {
        EnsureUsable();
        bool implicitTransaction = transaction is null;
        if (implicitTransaction) BeginTransaction();
        Checkpoint original = Capture();
        try
        {
            T result = operation();
            if (implicitTransaction) CommitTransaction();
            return result;
        }
        catch
        {
            if (TransactionState == DatabaseTransactionState.Active)
            {
                if (implicitTransaction) RollbackTransaction();
                else Restore(original);
            }
            throw;
        }
    }

    public void Recalculate() => Write(() =>
    {
        InstallCalculation(sheets);
        return true;
    });

    private void InstallCalculation(IReadOnlyList<SpreadsheetSheet> next)
    {
        ValidateWorkbook(next);
        var calculated = SpreadsheetFormulaEvaluator.Recalculate(next);
        ValidateWorkbook(calculated);
        InstallSnapshot(calculated);
        dirty = true;
    }

    private void InstallSnapshot(IReadOnlyList<SpreadsheetSheet> next)
    {
        WorkbookSnapshot replacement = SpreadsheetDatabaseDriver.BuildSnapshot(next, options);
        WorkbookSnapshot previous = snapshot;
        snapshot = replacement;
        sheets = next;
        previous.Dispose();
    }

    public long Insert(string table, IReadOnlyDictionary<string, DatabaseValue> values) => Write(() =>
    {
        InsertCore(table, values);
        return 1L;
    });

    public IReadOnlyList<DatabaseRow> InsertReturning(string table, IReadOnlyDictionary<string, DatabaseValue> values,
        IReadOnlyList<string> columns) => Write(() =>
    {
        if (columns.Count == 0) throw new InvalidOperationException("InsertReturning requires at least one return column.");
        DatabaseQuery query = InsertCore(table, values);
        var result = Select(query.Project(columns));
        if (result.Count != 1) throw new InvalidOperationException("The inserted spreadsheet record could not be read back.");
        return result;
    });

    private DatabaseQuery InsertCore(string table, IReadOnlyDictionary<string, DatabaseValue> values)
    {
        SheetView view = ResolveView(table, out bool cellsTable);
        var fields = NormaliseFields(values);
        var cells = CellDictionary(view.Sheet);
        if (cellsTable)
        {
            var key = RequireAddress(fields, out DatabaseValue address);
            if (cells.ContainsKey(key)) throw new InvalidOperationException($"Spreadsheet cell '{address.Value}' already exists.");
            ValidateCellFields(fields);
            cells.Add(key, CellValue(fields, previous: null));
            ReplaceSheet(view, cells);
            return new DatabaseQuery(view.CellsTable).Where("Address", "=", address);
        }
        int row = RequireRow(fields, out DatabaseValue rowKey);
        if (cells.Keys.Any(cell => cell.Row == row)) throw new InvalidOperationException($"Spreadsheet row {row} already exists.");
        var assignments = RowFields(view, fields);
        foreach (var (column, value) in assignments) cells.Add((row, column), value);
        ReplaceSheet(view, cells);
        return new DatabaseQuery(view.Table).Where("_Row", "=", rowKey);
    }

    public long Update(DatabaseQuery query, IReadOnlyDictionary<string, DatabaseValue> values) => Write(() =>
    {
        ValidateWrite(query);
        SheetView view = ResolveView(query.Table, out bool cellsTable);
        var fields = NormaliseFields(values);
        var cells = CellDictionary(view.Sheet);
        long count;
        if (cellsTable)
        {
            ValidateCellFields(fields);
            var addresses = SelectedAddresses(query);
            count = addresses.Count;
            foreach (var key in addresses) cells[key] = CellValue(fields, cells[key]);
        }
        else
        {
            var assignments = RowFields(view, fields);
            var rows = SelectedRows(query);
            count = rows.Count;
            foreach (int row in rows)
                foreach (var (column, value) in assignments) cells[(row, column)] = value;
        }
        if (count > 0) ReplaceSheet(view, cells);
        return count;
    });

    public long Delete(DatabaseQuery query) => Write(() =>
    {
        ValidateWrite(query);
        SheetView view = ResolveView(query.Table, out bool cellsTable);
        var cells = CellDictionary(view.Sheet);
        long count;
        if (cellsTable)
        {
            var addresses = SelectedAddresses(query);
            count = addresses.Count;
            foreach (var address in addresses) cells.Remove(address);
        }
        else
        {
            var rows = SelectedRows(query).ToHashSet();
            count = rows.Count;
            foreach (var address in cells.Keys.Where(address => rows.Contains(address.Row)).ToArray()) cells.Remove(address);
        }
        if (count > 0) ReplaceSheet(view, cells);
        return count;
    });

    private void ReplaceSheet(SheetView view, Dictionary<(int Row, int Column), SpreadsheetValue> cells)
    {
        var next = new SpreadsheetSheet(view.Sheet.Name, cells.OrderBy(cell => cell.Key.Row).ThenBy(cell => cell.Key.Column)
            .Select(cell => new SpreadsheetCell(cell.Key.Row, cell.Key.Column, cell.Value)).ToArray());
        InstallCalculation(sheets.Select(sheet => ReferenceEquals(sheet, view.Sheet) ? next : sheet).ToArray());
    }

    private static Dictionary<(int Row, int Column), SpreadsheetValue> CellDictionary(SpreadsheetSheet sheet) =>
        sheet.Cells.ToDictionary(cell => (cell.Row, cell.Column), cell => cell.Value);

    private IReadOnlyList<int> SelectedRows(DatabaseQuery query) =>
        Select(query.Project(["_Row"])).Select(row => checked((int)(long)row.Values[0].Value!)).ToArray();

    private IReadOnlyList<(int Row, int Column)> SelectedAddresses(DatabaseQuery query) =>
        Select(query.Project(["Address"])).Select(row => SpreadsheetCoordinates.ParseAddress((string)row.Values[0].Value!)).ToArray();

    private SheetView ResolveView(string table, out bool cellsTable)
    {
        EnsureUsable();
        DatabaseQuery.ValidateIdentifier(table);
        foreach (var view in snapshot.Views)
        {
            if (string.Equals(view.Table, table, StringComparison.OrdinalIgnoreCase))
            {
                cellsTable = false;
                return view;
            }
            if (string.Equals(view.CellsTable, table, StringComparison.OrdinalIgnoreCase))
            {
                cellsTable = true;
                return view;
            }
        }
        throw new InvalidOperationException($"Spreadsheet table '{table}' does not support writes.");
    }

    private static Dictionary<string, DatabaseValue> NormaliseFields(IReadOnlyDictionary<string, DatabaseValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var result = new Dictionary<string, DatabaseValue>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            DatabaseQuery.ValidateIdentifier(name);
            if (value is null || !result.TryAdd(name, value))
                throw new InvalidOperationException($"Invalid or duplicate spreadsheet field '{name}'.");
        }
        return result;
    }

    private int RequireRow(Dictionary<string, DatabaseValue> fields, out DatabaseValue key)
    {
        if (!fields.Remove("_Row", out DatabaseValue? value) || value.Value is not long row ||
            row <= options.HeaderRow || row > SpreadsheetCoordinates.MaxRows)
            throw new InvalidOperationException("A spreadsheet row insert requires an explicit _Row after the header row.");
        key = value;
        return (int)row;
    }

    private static (int Row, int Column) RequireAddress(Dictionary<string, DatabaseValue> fields, out DatabaseValue key)
    {
        if (!fields.Remove("Address", out DatabaseValue? value) || value.Value is not string address)
            throw new InvalidOperationException("A spreadsheet cell insert requires an explicit Address.");
        var position = SpreadsheetCoordinates.ParseAddress(address);
        if (!address.Equals(SpreadsheetCoordinates.Address(position.Row, position.Column), StringComparison.Ordinal))
            throw new InvalidOperationException("A spreadsheet cell address must be canonical, for example B3.");
        key = value;
        return position;
    }

    private Dictionary<int, SpreadsheetValue> RowFields(SheetView view, IReadOnlyDictionary<string, DatabaseValue> fields)
    {
        if (fields.Count == 0) throw new InvalidOperationException("A spreadsheet row write requires at least one worksheet value.");
        var mapped = new Dictionary<int, SpreadsheetValue>();
        foreach (var (name, value) in fields)
        {
            bool found = false;
            foreach (var column in view.Columns)
            {
                if (!column.Value.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                mapped.Add(column.Key, Literal(value));
                found = true;
                break;
            }
            if (!found) throw new InvalidOperationException($"Spreadsheet column '{name}' is unknown or read-only.");
        }
        return mapped;
    }

    private static void ValidateCellFields(IReadOnlyDictionary<string, DatabaseValue> fields)
    {
        if (fields.Count == 0 || fields.Keys.Any(name => !name.Equals("Value", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("Formula", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Spreadsheet cell writes accept only Value and Formula after the primary key.");
    }

    private SpreadsheetValue CellValue(IReadOnlyDictionary<string, DatabaseValue> fields, SpreadsheetValue? previous)
    {
        bool hasValue = fields.TryGetValue("Value", out var value);
        var literal = hasValue ? Literal(value!) : previous is null ? Literal(new DatabaseValue(null)) :
            previous with { Formula = null };
        if (!fields.TryGetValue("Formula", out DatabaseValue? formula) || formula.Value is null) return literal;
        if (formula.Value is not string text || string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("A spreadsheet formula must be a nonempty string or NULL.");
        ValidateText(text);
        return literal with { Formula = text };
    }

    private SpreadsheetValue Literal(DatabaseValue value)
    {
        if (value.Kind == "Blob") throw new InvalidOperationException("Spreadsheet cells do not support binary values.");
        bool xlsx = Path.GetExtension(options.Path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
        if (value.Kind == "Duration" && xlsx)
            throw new InvalidOperationException("The XLSX spreadsheet driver does not support writing native duration values. Use a string or numeric value.");
        if (value.Value is string text)
        {
            ValidateText(text);
            if (xlsx && text.Length > 32_767)
                throw new InvalidOperationException("The cell text exceeds the XLSX format's supported length.");
        }
        return new SpreadsheetValue(value, value.Kind);
    }

    private static void ValidateWrite(DatabaseQuery query)
    {
        if (query.HasWriteIncompatibleShape)
            throw new InvalidOperationException("Spreadsheet Update and Delete require a single worksheet table without projection, ordering or pagination.");
        if (!query.HasFilters && !query.AllowAllRows)
            throw new InvalidOperationException("Spreadsheet Update and Delete require a predicate or an explicit AllRows selection.");
    }

    private static void ValidateText(string value)
    {
        ValidateTextLength(value);
        XmlConvert.VerifyXmlChars(value);
    }

    private static void ValidateTextLength(string value)
    {
        if (value.Length > MaxCellText) throw new InvalidOperationException("A spreadsheet cell contains too much text.");
    }

    private static void ValidateWorkbook(IReadOnlyList<SpreadsheetSheet> workbook)
    {
        long cells = 0, characters = 0;
        foreach (var sheet in workbook)
        {
            cells += sheet.Cells.Count;
            if (cells > MaxCells) throw new InvalidOperationException("The workbook contains too many populated cells.");
            foreach (var cell in sheet.Cells)
            {
                if (cell.Row is < 1 or > SpreadsheetCoordinates.MaxRows || cell.Column is < 1 or > SpreadsheetCoordinates.MaxColumns)
                    throw new InvalidOperationException("A spreadsheet cell is outside the worksheet limits.");
                if (cell.Value.Value.Value is string text)
                {
                    // XLSX can contain decoded control characters in escaped
                    // strings. Preserve query access to those source cells even
                    // when the writer would refuse to serialize an unsafe edit.
                    ValidateTextLength(text);
                    characters += text.Length;
                }
                if (cell.Value.Formula is string formula)
                {
                    ValidateTextLength(formula);
                    characters += formula.Length;
                }
                if (characters > MaxWorkbookText) throw new InvalidOperationException("Workbook values exceed the spreadsheet driver's text size limit.");
            }
        }
    }

    private static bool SameWorkbook(IReadOnlyList<SpreadsheetSheet> left, IReadOnlyList<SpreadsheetSheet> right)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
        {
            if (left[i].Name != right[i].Name || left[i].Cells.Count != right[i].Cells.Count) return false;
            var cells = CellDictionary(left[i]);
            foreach (var cell in right[i].Cells)
            {
                if (!cells.TryGetValue((cell.Row, cell.Column), out var other) ||
                    other.Kind != cell.Value.Kind || other.Formula != cell.Value.Formula ||
                    !Equals(other.Value.Value, cell.Value.Value.Value)) return false;
            }
        }
        return true;
    }

    public IReadOnlyList<string> EditablePrimaryKey(string table)
    {
        ResolveView(table, out bool cellsTable);
        return cellsTable ? ["Address"] : ["_Row"];
    }

    public bool CanEditColumn(string table, string column)
    {
        if (string.Equals(table, SpreadsheetDatabaseDriver.SheetTable, StringComparison.OrdinalIgnoreCase)) return false;
        SheetView view = ResolveView(table, out bool cellsTable);
        return CanEditField(view, cellsTable, column);
    }

    public bool CanInsertColumn(string table, string column)
    {
        if (string.Equals(table, SpreadsheetDatabaseDriver.SheetTable, StringComparison.OrdinalIgnoreCase)) return false;
        SheetView view = ResolveView(table, out bool cellsTable);
        return column.Equals(cellsTable ? "Address" : "_Row", StringComparison.OrdinalIgnoreCase) || CanEditField(view, cellsTable, column);
    }

    private static bool CanEditField(SheetView view, bool cellsTable, string column) => cellsTable ?
        column.Equals("Value", StringComparison.OrdinalIgnoreCase) ||
            column.Equals("Formula", StringComparison.OrdinalIgnoreCase) :
            view.Columns.Values.Contains(column, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<DatabaseRow> SelectForEdit(DatabaseQuery query)
    {
        EnsureActive();
        return Select(query);
    }

    public IReadOnlyList<DatabaseRow> QuerySql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) =>
        throw new InvalidOperationException("The spreadsheet driver supports portable DBQuery operations, not raw SQL.");

    public long ExecuteSql(string sql, IReadOnlyDictionary<string, DatabaseValue> parameters) =>
        throw new InvalidOperationException("The spreadsheet driver supports portable database operations, not raw SQL.");

    private void EnsureUsable()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (unknown) throw new InvalidOperationException("The spreadsheet transaction outcome is unknown. Reopen the database.");
    }

    private void EnsureActive()
    {
        EnsureUsable();
        if (transaction is null) throw new InvalidOperationException("No spreadsheet transaction is active.");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        transaction = null;
        savepoints.Clear();
        snapshot.Dispose();
    }
}
