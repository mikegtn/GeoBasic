using System.Security.Cryptography;
using System.Xml;
using SheetView = GeoBasic.Core.SpreadsheetDatabaseDriver.SheetView;
using WorkbookSnapshot = GeoBasic.Core.SpreadsheetDatabaseDriver.WorkbookSnapshot;

namespace GeoBasic.Core;

/// <summary>Workbook-specific structure, formatting and calculation capabilities exposed to the language.</summary>
public interface ISpreadsheetDatabaseConnection
{
    void Recalculate();
    void CreateWorksheet(string name, IReadOnlyList<string> headers);
    void FormatRange(string sheet, string range, IReadOnlyDictionary<string, string> options);
    void SetSharedFormula(string sheet, string range, string formula);
    void SetArrayFormula(string sheet, string range, string formula);
    void ClearArrayFormula(string sheet, string range);
}

/// <summary>Edits a private workbook model and replaces the source package only when committing.</summary>
internal sealed class SpreadsheetDatabaseConnection : IDatabaseConnection, IDatabaseUiEditConnection,
    ISpreadsheetDatabaseConnection, IDatabaseBatchInsertConnection
{
    private const int MaxCells = 500_000;
    private const int MaxCellText = 1_048_576;
    private const long MaxWorkbookText = 32L * 1024 * 1024;
    private static readonly object CommitGate = new();
    private readonly SpreadsheetSource options;
    private IReadOnlyList<SpreadsheetSheet> sheets;
    private IReadOnlyList<SpreadsheetSheet> persisted;
    private IReadOnlyList<SpreadsheetFormat> formats = [];
    private WorkbookSnapshot snapshot;
    private byte[] fingerprint;
    private Checkpoint? transaction;
    private bool dirty;
    private bool unknown;
    private bool disposed;
    private readonly List<(string Name, Checkpoint State)> savepoints = [];

    private sealed record Checkpoint(IReadOnlyList<SpreadsheetSheet> Sheets,
        IReadOnlyList<SpreadsheetFormat> Formats, bool Dirty);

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
        IReadOnlyList<SpreadsheetSheet> original;
        byte[] initial;
        // Keep the package stable while both hashing and reading its content.
        lock (CommitGate)
        {
            if (!File.Exists(absolutePath)) CreateWorkbook(absolutePath);
            absolutePath = new FileInfo(absolutePath).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? absolutePath;
            options = options with { Path = absolutePath };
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

    private static void CreateWorkbook(string path)
    {
        string extension = Path.GetExtension(path);
        if (!extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".ods", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The spreadsheet driver supports .xlsx and .ods files.");
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".geobasic-{Guid.NewGuid():N}{extension}");
        try
        {
            SpreadsheetWorkbookWriter.Create(temporary, "Sheet1");
            _ = SpreadsheetWorkbookReader.Read(temporary);
            // Opening a new database creates it, but must never replace any
            // file another process may have created in the meantime.
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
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
    public IReadOnlyList<string> Tables()
    {
        EnsureUsable();
        return snapshot.Tables;
    }

    public IReadOnlyList<string> Columns(string table)
    {
        EnsureUsable();
        DatabaseQuery.ValidateIdentifier(table);
        return snapshot.Columns.TryGetValue(table, out var columns) ? columns : QuerySnapshot.Columns(table);
    }

    private DatabaseQuery ResolveQuery(DatabaseQuery query, bool projectionRequired = true)
    {
        // Resolve against the generated worksheet metadata before delegating
        // SQL. SQLite otherwise accepts some unknown quoted columns as string
        // literals, which would make a misspelled write predicate dangerous.
        query.ValidateRead(projectionRequired);
        EnsureUsable();
        var resolved = query.Resolve(name => DatabaseQuery.ResolveIdentifier(name, snapshot.Tables), _ => { }, Columns);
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
        if (dirty && (formats.Count > 0 || !SameWorkbook(persisted, sheets))) PersistWorkbook();
        transaction = null;
        savepoints.Clear();
        formats = [];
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
                SpreadsheetWorkbookWriter.Write(options.Path, temporary, persisted, sheets, formats);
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

    private Checkpoint Capture() => new(sheets, formats, dirty);

    private void Restore(Checkpoint original)
    {
        if (!ReferenceEquals(original.Sheets, sheets)) InstallSnapshot(original.Sheets);
        formats = original.Formats;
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

    public void CreateWorksheet(string name, IReadOnlyList<string> headers) => Write(() =>
    {
        SpreadsheetWorkbookWriter.ValidateSheetName(name);
        ArgumentNullException.ThrowIfNull(headers);
        if (sheets.Any(sheet => string.Equals(sheet.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Worksheet '{name}' already exists.");
        if (headers.Count > SpreadsheetDatabaseDriver.MaxViewColumns)
            throw new InvalidOperationException("A spreadsheet row table cannot exceed 1998 populated columns.");
        var cells = new List<SpreadsheetCell>(headers.Count);
        for (int column = 0; column < headers.Count; column++)
        {
            ArgumentNullException.ThrowIfNull(headers[column]);
            cells.Add(new SpreadsheetCell(options.HeaderRow, column + 1, Literal(new DatabaseValue(headers[column]))));
        }
        InstallCalculation(sheets.Append(new SpreadsheetSheet(name, cells)).ToArray());
        return true;
    });

    public void FormatRange(string sheet, string range, IReadOnlyDictionary<string, string> options) => Write(() =>
    {
        var target = FindSheet(sheet);
        ArgumentException.ThrowIfNullOrWhiteSpace(range);
        ArgumentNullException.ThrowIfNull(options);
        var format = SpreadsheetFormat.Create(target.Name, SpreadsheetRange.Parse(range), options);
        if (format.Options.Count == 0) return true;
        formats = formats.Append(format).ToArray();
        dirty = true;
        return true;
    });

    public void SetSharedFormula(string sheet, string range, string formula) => Write(() =>
    {
        var target = FindSheet(sheet);
        var area = FormulaRange(range);
        ValidateFormula(formula);
        RejectArrayOverlap(target, area);
        var cells = CellDictionary(target);
        long formulaCharacters = 0;
        for (int row = area.FirstRow; row <= area.LastRow; row++)
            for (int column = area.FirstColumn; column <= area.LastColumn; column++)
            {
                string translated = SpreadsheetFormulaCopy.Translate(formula, row - area.FirstRow, column - area.FirstColumn);
                ValidateFormula(translated);
                formulaCharacters += translated.Length;
                if (formulaCharacters > MaxWorkbookText)
                    throw new InvalidOperationException("Shared formulas exceed the spreadsheet driver's text size limit.");
                var value = cells.GetValueOrDefault((row, column)) ?? new SpreadsheetValue(new DatabaseValue(null), "Null");
                cells[(row, column)] = value with { Formula = translated };
            }
        ReplaceSheet(target, cells);
        return true;
    });

    public void SetArrayFormula(string sheet, string range, string formula) => Write(() =>
    {
        var target = FindSheet(sheet);
        var area = FormulaRange(range);
        ValidateFormula(formula);
        RejectArrayOverlap(target, area, allowExact: true);
        var existing = target.ArrayFormulas.FirstOrDefault(group => group.Range == area);
        if (existing?.Formula == formula) return true;
        var cells = CellDictionary(target);
        var blank = new SpreadsheetValue(new DatabaseValue(null), "Null");
        for (int row = area.FirstRow; row <= area.LastRow; row++)
            for (int column = area.FirstColumn; column <= area.LastColumn; column++)
                cells[(row, column)] = row == area.FirstRow && column == area.FirstColumn ?
                    blank with { Formula = formula } : blank;
        var replacement = new SpreadsheetArrayFormula(area, formula);
        var groups = existing is null ? target.ArrayFormulas.Append(replacement).ToArray() :
            target.ArrayFormulas.Select(group => group.Range == area ? replacement : group).ToArray();
        ReplaceSheet(target, cells, groups);
        return true;
    });

    public void ClearArrayFormula(string sheet, string range) => Write(() =>
    {
        var target = FindSheet(sheet);
        var area = FormulaRange(range);
        if (!target.ArrayFormulas.Any(group => group.Range == area))
            throw new InvalidOperationException("ClearArrayFormula requires the exact range of an array formula.");
        var cells = CellDictionary(target);
        foreach (var address in cells.Keys.Where(key => area.Contains(key.Row, key.Column)).ToArray())
            cells[address] = cells[address] with { Formula = null };
        ReplaceSheet(target, cells, target.ArrayFormulas.Where(group => group.Range != area).ToArray());
        return true;
    });

    private SpreadsheetSheet FindSheet(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var matches = sheets.Where(sheet => sheet.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Worksheet '{name}' was not found or is ambiguous.");
        return matches[0];
    }

    private static SpreadsheetRange FormulaRange(string range)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(range);
        var area = SpreadsheetRange.Parse(range);
        if (area.Area > SpreadsheetRange.MaxArrayCells)
            throw new InvalidOperationException("A shared or array formula range cannot exceed 100,000 cells.");
        return area;
    }

    private static void RejectArrayOverlap(SpreadsheetSheet sheet, SpreadsheetRange range, bool allowExact = false)
    {
        if (sheet.ArrayFormulas.Any(group => (!allowExact || group.Range != range) && group.Range.Overlaps(range)))
            throw new InvalidOperationException("Cannot change part of a spreadsheet array formula. Replace or clear its exact range first.");
    }

    private static void RejectArrayCell(SheetView view, (int Row, int Column) position)
    {
        if (view.IsArrayMember(position))
            throw new InvalidOperationException("Cannot edit an array formula cell. Replace or clear its exact range first.");
    }

    private void InstallCalculation(IReadOnlyList<SpreadsheetSheet> next, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateWorkbook(next);
        var calculated = SpreadsheetFormulaEvaluator.Recalculate(next);
        cancellationToken.ThrowIfCancellationRequested();
        // Literal-only recalculation returns the same, already validated snapshot.
        if (!ReferenceEquals(next, calculated)) ValidateWorkbook(calculated);
        if (!SameWorkbook(sheets, calculated)) InstallSnapshot(calculated, cancellationToken);
        dirty = true;
    }

    private void InstallSnapshot(IReadOnlyList<SpreadsheetSheet> next, CancellationToken cancellationToken = default)
    {
        WorkbookSnapshot replacement = SpreadsheetDatabaseDriver.BuildSnapshot(next, options, cancellationToken);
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

    public long InsertMany(string table, IReadOnlyList<IReadOnlyDictionary<string, DatabaseValue>> rows,
        CancellationToken cancellationToken) => Write(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0) return 0L;
        SheetView view = ResolveView(table, out bool cellsTable);
        var cells = CellDictionary(view.Sheet);
        var occupiedRows = cellsTable ? null : cells.Keys.Select(key => key.Row).ToHashSet();
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InsertIntoCells(view, cells, occupiedRows, row);
            if (cells.Count > MaxCells)
                throw new InvalidOperationException("The workbook contains too many populated cells.");
        }
        ReplaceSheet(view.Sheet, cells, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return (long)rows.Count;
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
        var cells = CellDictionary(view.Sheet);
        var occupiedRows = cellsTable ? null : cells.Keys.Select(key => key.Row).ToHashSet();
        var key = InsertIntoCells(view, cells, occupiedRows, values);
        ReplaceSheet(view.Sheet, cells);
        return new DatabaseQuery(cellsTable ? view.CellsTable : view.Table).Where(cellsTable ? "Address" : "_Row", "=", key);
    }

    private DatabaseValue InsertIntoCells(SheetView view, Dictionary<(int Row, int Column), SpreadsheetValue> cells,
        HashSet<int>? occupiedRows, IReadOnlyDictionary<string, DatabaseValue> values)
    {
        var fields = NormaliseFields(values);
        if (occupiedRows is null)
        {
            var key = RequireAddress(fields, out DatabaseValue address);
            RejectArrayCell(view, key);
            if (cells.ContainsKey(key)) throw new InvalidOperationException($"Spreadsheet cell '{address.Value}' already exists.");
            ValidateCellFields(fields);
            cells.Add(key, CellValue(fields, previous: null));
            return address;
        }
        int row = RequireRow(fields, out DatabaseValue rowKey);
        if (!occupiedRows.Add(row)) throw new InvalidOperationException($"Spreadsheet row {row} already exists.");
        var assignments = RowFields(view, fields);
        foreach (var (column, value) in assignments)
        {
            RejectArrayCell(view, (row, column));
            cells.Add((row, column), value);
        }
        return rowKey;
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
            foreach (var key in addresses)
            {
                RejectArrayCell(view, key);
                cells[key] = CellValue(fields, cells[key]);
            }
        }
        else
        {
            var assignments = RowFields(view, fields);
            var rows = SelectedRows(query);
            count = rows.Count;
            foreach (int row in rows)
                foreach (var (column, value) in assignments)
                {
                    RejectArrayCell(view, (row, column));
                    cells[(row, column)] = value;
                }
        }
        if (count > 0) ReplaceSheet(view.Sheet, cells);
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
            foreach (var address in addresses)
            {
                RejectArrayCell(view, address);
                cells.Remove(address);
            }
        }
        else
        {
            var rows = SelectedRows(query).ToHashSet();
            count = rows.Count;
            if (rows.Any(view.IsArrayRow))
                throw new InvalidOperationException("Cannot delete a row containing an array formula. Replace or clear its exact range first.");
            foreach (var address in cells.Keys.Where(address => rows.Contains(address.Row)).ToArray())
            {
                cells.Remove(address);
            }
        }
        if (count > 0) ReplaceSheet(view.Sheet, cells);
        return count;
    });

    private void ReplaceSheet(SpreadsheetSheet sheet, Dictionary<(int Row, int Column), SpreadsheetValue> cells,
        IReadOnlyList<SpreadsheetArrayFormula>? groups = null, CancellationToken cancellationToken = default)
    {
        var next = sheet with
        {
            Cells = cells.OrderBy(cell => cell.Key.Row).ThenBy(cell => cell.Key.Column)
                .Select(cell => new SpreadsheetCell(cell.Key.Row, cell.Key.Column, cell.Value)).ToArray(),
            ArrayFormulas = groups ?? sheet.ArrayFormulas
        };
        if (SameSheet(sheet, next)) return;
        InstallCalculation(sheets.Select(existing => ReferenceEquals(existing, sheet) ? next : existing).ToArray(), cancellationToken);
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
            if (!view.ColumnNumbers.TryGetValue(name, out int column))
                throw new InvalidOperationException($"Spreadsheet column '{name}' is unknown or read-only.");
            mapped.Add(column, Literal(value));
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
        if (formula.Value is not string text)
            throw new InvalidOperationException("A spreadsheet formula must be a nonempty string or NULL.");
        ValidateFormula(text);
        return literal with { Formula = text };
    }

    private void ValidateFormula(string formula)
    {
        if (string.IsNullOrWhiteSpace(formula))
            throw new InvalidOperationException("A spreadsheet formula must be a nonempty string.");
        ValidateText(formula);
        if (Path.GetExtension(options.Path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase) && formula.Length > 8_192)
            throw new InvalidOperationException("The formula exceeds the XLSX format's supported length.");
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
        for (int i = 0; i < left.Count; i++) if (!SameSheet(left[i], right[i])) return false;
        return true;
    }

    private static bool SameSheet(SpreadsheetSheet left, SpreadsheetSheet right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Name != right.Name || left.Cells.Count != right.Cells.Count ||
            !left.ArrayFormulas.SequenceEqual(right.ArrayFormulas)) return false;
        // Snapshots are normally sorted by cell position. Retain support for
        // non-canonical source ordering without allocating a lookup on every
        // ordinary comparison.
        for (int i = 0; i < left.Cells.Count; i++)
        {
            var previous = left.Cells[i];
            var current = right.Cells[i];
            if (previous.Row != current.Row || previous.Column != current.Column)
                return SameUnorderedCells(left, right);
            if (!SameValue(previous.Value, current.Value)) return false;
        }
        return true;
    }

    private static bool SameUnorderedCells(SpreadsheetSheet left, SpreadsheetSheet right)
    {
        var cells = CellDictionary(left);
        foreach (var cell in right.Cells)
        {
            if (!cells.TryGetValue((cell.Row, cell.Column), out var other) ||
                !SameValue(other, cell.Value)) return false;
        }
        return true;
    }

    private static bool SameValue(SpreadsheetValue left, SpreadsheetValue right) =>
        left.Kind == right.Kind && left.Formula == right.Formula && Equals(left.Value.Value, right.Value.Value);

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
