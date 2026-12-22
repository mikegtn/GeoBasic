using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

const string arrayFormula = "IF(SEQUENCE(20000,1)<=10000,SEQUENCE(20000,1)*3,SEQUENCE(20000,1)*2)";
const string matrixFormula = "MMULT(SEQUENCE(120,4),SEQUENCE(4,120))";
const int maxColumns = 16384;
const int coordinateCount = 200000;
var literal = Enumerable.Range(1, 100_000).Select(i => new Cell((i - 1) / 100 + 1, (i - 1) % 100 + 1, (long)i, "Integer", null)).ToArray();
var headers = Enumerable.Range(1, 10).Select(column => new Cell(1, column, "Field" + column, "String", null));
var data = Enumerable.Range(2, 2_000).SelectMany(row => Enumerable.Range(1, 10).Select(column =>
    new Cell(row, column, (long)row * 100 + column, "Integer", null)));
var snapshot = headers.Concat(data).ToArray();
string? selectedCase = args.Length == 1 ? args[0] : null;
if (args.Length > 1 || selectedCase is not null && selectedCase is not ("literal_recalculation" or "array_formula" or "matrix_multiply" or "cell_coordinates" or "query_snapshot"))
    throw new ArgumentException("Expected one benchmark case name or no arguments.");

long matrixChecksum = 0;
for (int row = 0; row < 120; row++)
for (int column = 0; column < 120; column++)
for (int k = 0; k < 4; k++)
    matrixChecksum += (row * 4L + k + 1) * (k * 120L + column + 1);
long coordinateChecksum = 0;
for (int i = 0; i < coordinateCount; i++) coordinateChecksum += i + 1L + i % maxColumns + 1;

Measure("literal_recalculation", Literal, 5_000_050_000L, 30);
Measure("array_formula", ArrayFormula, 450_025_000L, 50);
Measure("matrix_multiply", MatrixFormula, matrixChecksum, 50);
Measure("cell_coordinates", Coordinates, coordinateChecksum, 8);
Measure("query_snapshot", Snapshot, 22_010L, 4);

long Literal()
{
    if (literal.Any(cell => cell.Formula is not null)) throw new InvalidOperationException("Expected literals.");
    return Sum(literal, 100_000);
}

// Direct typed references include the intermediate array operations and
// materialised result cells, but no general parser or dependency engine.
long ArrayFormula()
{
    long[] condition = Sequence(20_000), first = Sequence(20_000), second = Sequence(20_000);
    bool[] mask = new bool[condition.Length];
    for (int i = 0; i < condition.Length; i++)
    {
        mask[i] = condition[i] <= 10000;
        first[i] *= 3;
        second[i] *= 2;
    }
    var result = new Cell[mask.Length];
    for (int i = 0; i < result.Length; i++) result[i] = new(i + 1, 1, mask[i] ? first[i] : second[i], "Integer", i == 0 ? arrayFormula : null);
    return Sum(result, 20_000);
}

long MatrixFormula()
{
    long[] left = Sequence(120 * 4), right = Sequence(4 * 120);
    var result = new Cell[120 * 120];
    for (int row = 0; row < 120; row++)
    for (int column = 0; column < 120; column++)
    {
        long value = 0;
        for (int k = 0; k < 4; k++) value += left[row * 4 + k] * right[k * 120 + column];
        result[row * 120 + column] = new(row + 1, column + 1, value, "Integer", row == 0 && column == 0 ? matrixFormula : null);
    }
    return Sum(result, 14_400);
}

static long[] Sequence(int size)
{
    var result = new long[size];
    for (int i = 0; i < size; i++) result[i] = i + 1;
    return result;
}

static long Sum(Cell[] cells, int count)
{
    if (cells.Length != count) throw new InvalidOperationException("Incorrect result cell count.");
    long sum = 0;
    foreach (var cell in cells)
    {
        if (cell.Kind != "Integer" || cell.Value is not long number) throw new InvalidOperationException("Incorrect result type.");
        sum += number;
    }
    return sum;
}

static string ColumnName(int column)
{
    Span<char> buffer = stackalloc char[7];
    int start = buffer.Length;
    while (column > 0)
    {
        column--;
        buffer[--start] = (char)('A' + column % 26);
        column /= 26;
    }
    return new string(buffer[start..]);
}

static string Address(int row, int column) => ColumnName(column) + row.ToString(CultureInfo.InvariantCulture);

static (int Row, int Column) ParseAddress(string address)
{
    int column = 0, index = 0;
    while (index < address.Length && char.IsAsciiLetter(address[index])) column = column * 26 + char.ToUpperInvariant(address[index++]) - 'A' + 1;
    if (column is < 1 or > maxColumns || !int.TryParse(address.AsSpan(index), NumberStyles.None, CultureInfo.InvariantCulture, out int row) || row is < 1 or > 1_048_576)
        throw new InvalidOperationException("Invalid cell address.");
    return (row, column);
}

long Coordinates()
{
    long sum = 0;
    for (int i = 0; i < coordinateCount; i++)
    {
        int row = i + 1, column = i % maxColumns + 1;
        string name = ColumnName(column), address = Address(row, column);
        var parsed = ParseAddress(address);
        if (parsed != (row, column) || !address.StartsWith(name, StringComparison.Ordinal)) throw new InvalidOperationException("Coordinate did not round-trip.");
        sum += parsed.Row + parsed.Column;
    }
    return sum;
}

long Snapshot()
{
    using var db = new SqliteConnection("Data Source=:memory:");
    db.Open();
    using (var schema = db.CreateCommand())
    {
        schema.CommandText = "CREATE TABLE _Sheets (Name TEXT, TableName TEXT, CellsTableName TEXT);" +
            "CREATE TABLE Data (_Row INTEGER PRIMARY KEY, _RowTitle TEXT, " + string.Join(", ", Enumerable.Range(1, 10).Select(c => "Field" + c)) + ");" +
            "CREATE TABLE Data_Cells (Address TEXT PRIMARY KEY, Row INTEGER, Column TEXT, Value, Kind TEXT, Formula TEXT, RowTitle TEXT, ColumnTitle TEXT);";
        schema.ExecuteNonQuery();
    }
    using (var tx = db.BeginTransaction())
    {
        using var sheets = db.CreateCommand();
        sheets.Transaction = tx;
        sheets.CommandText = "INSERT INTO _Sheets VALUES ('Data','Data','Data_Cells')";
        sheets.ExecuteNonQuery();
        using var rowInsert = Insert(db, tx, "Data", 12);
        using var cellInsert = Insert(db, tx, "Data_Cells", 8);
        var titles = snapshot.Take(10).ToDictionary(c => c.Column, c => (string)c.Value);
        var columnNames = Enumerable.Range(1, 10).ToDictionary(c => c, ColumnName);
        foreach (var group in snapshot.GroupBy(c => c.Row).OrderBy(g => g.Key))
        {
            Cell[] cells = group.ToArray();
            string title = Convert.ToString(cells[0].Value, CultureInfo.InvariantCulture)!;
            if (group.Key > 1)
            {
                rowInsert.Parameters[0].Value = group.Key;
                rowInsert.Parameters[1].Value = title;
                foreach (var c in cells) rowInsert.Parameters[c.Column + 1].Value = c.Value;
                rowInsert.ExecuteNonQuery();
            }
            foreach (var c in cells)
            {
                var name = columnNames[c.Column];
                object[] values = [name + c.Row.ToString(CultureInfo.InvariantCulture), c.Row, name, c.Value, c.Kind, (object?)c.Formula ?? DBNull.Value, title, titles[c.Column]];
                for (int i = 0; i < values.Length; i++) cellInsert.Parameters[i].Value = values[i];
                cellInsert.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }
    using (var query = db.CreateCommand())
    {
        query.CommandText = "SELECT Value, Column, RowTitle, ColumnTitle FROM Data_Cells WHERE Address='J2001'";
        using var reader = query.ExecuteReader();
        if (!reader.Read() || reader.GetInt64(0) != 200110 || reader.GetString(1) != "J" || reader.GetString(2) != "200101" || reader.GetString(3) != "Field10" || reader.Read())
            throw new InvalidOperationException("Incorrect snapshot.");
    }
    using var count = db.CreateCommand();
    count.CommandText = "SELECT (SELECT COUNT(*) FROM Data) + (SELECT COUNT(*) FROM Data_Cells)";
    return (long)count.ExecuteScalar()!;
}

static SqliteCommand Insert(SqliteConnection db, SqliteTransaction tx, string table, int width)
{
    var command = db.CreateCommand();
    command.Transaction = tx;
    var names = Enumerable.Range(0, width).Select(i => "$p" + i).ToArray();
    command.CommandText = $"INSERT INTO {table} VALUES ({string.Join(",", names)})";
    foreach (string name in names) command.Parameters.AddWithValue(name, DBNull.Value);
    command.Prepare();
    return command;
}

void Measure(string name, Func<long> workload, long expected, int repetitions)
{
    if (selectedCase is not null && name != selectedCase) return;
    void Run() { if (workload() != expected) throw new InvalidOperationException($"Unexpected {name} checksum."); }
    for (int i = 0; i < 3; i++) Run();
    var samples = new double[5];
    for (int sample = 0; sample < samples.Length; sample++)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < repetitions; i++) Run();
        samples[sample] = Stopwatch.GetElapsedTime(started).TotalMilliseconds / repetitions;
    }
    Console.WriteLine(JsonSerializer.Serialize(new { name, repetitions, checksum = expected, samples_ms = samples, median_ms = samples.Order().ElementAt(samples.Length / 2) }));
}

sealed record Cell(int Row, int Column, object Value, string Kind, string? Formula);
