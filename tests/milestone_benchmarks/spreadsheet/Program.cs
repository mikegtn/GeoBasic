using System.Diagnostics;
using System.Text.Json;
using GeoBasic.Core;

var literal = new SpreadsheetSheet("Literal", Enumerable.Range(1, 100_000)
    .Select(index => new SpreadsheetCell((index - 1) / 100 + 1, (index - 1) % 100 + 1,
        new SpreadsheetValue(new DatabaseValue((long)index), "Integer"))).ToArray());
var array = new SpreadsheetSheet("ArrayResult", [])
{
    ArrayFormulas = [new(new SpreadsheetRange(1, 1, 20_000, 1),
        "IF(SEQUENCE(20000,1)<=10000,SEQUENCE(20000,1)*3,SEQUENCE(20000,1)*2)")]
};
var matrix = new SpreadsheetSheet("MatrixResult", [])
{
    ArrayFormulas = [new(new SpreadsheetRange(1, 1, 120, 120), "MMULT(SEQUENCE(120,4),SEQUENCE(4,120))")]
};
var headers = Enumerable.Range(1, 10).Select(column => new SpreadsheetCell(1, column,
    new SpreadsheetValue(new DatabaseValue("Field" + column), "String")));
var data = Enumerable.Range(2, 2_000).SelectMany(row => Enumerable.Range(1, 10).Select(column =>
    new SpreadsheetCell(row, column, new SpreadsheetValue(new DatabaseValue((long)row * 100 + column), "Integer"))));
var snapshotSheet = new SpreadsheetSheet("Data", headers.Concat(data).ToArray());
string? selectedCase = args.Length == 1 ? args[0] : null;
if (args.Length > 1 || selectedCase is not null && selectedCase is not ("literal_recalculation" or "array_formula" or "matrix_multiply" or "cell_coordinates" or "query_snapshot"))
    throw new ArgumentException("Expected one benchmark case name or no arguments.");

long matrixChecksum = 0;
for (int row = 0; row < 120; row++)
for (int column = 0; column < 120; column++)
for (int k = 0; k < 4; k++)
    matrixChecksum += (row * 4L + k + 1) * (k * 120L + column + 1);

const int coordinateCount = 200_000;
long coordinateChecksum = 0;
for (int index = 0; index < coordinateCount; index++)
    coordinateChecksum += index + 1L + index % SpreadsheetCoordinates.MaxColumns + 1;

Measure("literal_recalculation", () => Sum(SpreadsheetFormulaEvaluator.Recalculate([literal])[0], 100_000),
    5_000_050_000L, 30);
Measure("array_formula", () => Sum(SpreadsheetFormulaEvaluator.Recalculate([array])[0], 20_000),
    450_025_000L, 50);
Measure("matrix_multiply", () => Sum(SpreadsheetFormulaEvaluator.Recalculate([matrix])[0], 14_400),
    matrixChecksum, 50);
Measure("cell_coordinates", Coordinates, coordinateChecksum, 8);
Measure("query_snapshot", Snapshot, 22_010L, 4);

long Sum(SpreadsheetSheet sheet, int count)
{
    if (sheet.Cells.Count != count) throw new InvalidOperationException("Incorrect result cell count.");
    long sum = 0;
    foreach (var cell in sheet.Cells)
    {
        if (cell.Value.Kind != "Integer" || cell.Value.Value.Value is not long number)
            throw new InvalidOperationException("Incorrect formula result type.");
        sum = checked(sum + number);
    }
    return sum;
}

long Coordinates()
{
    long sum = 0;
    for (int index = 0; index < coordinateCount; index++)
    {
        int row = index + 1, column = index % SpreadsheetCoordinates.MaxColumns + 1;
        string name = SpreadsheetCoordinates.ColumnName(column);
        string address = SpreadsheetCoordinates.Address(row, column);
        var parsed = SpreadsheetCoordinates.ParseAddress(address);
        if (parsed != (row, column) || !address.StartsWith(name, StringComparison.Ordinal))
            throw new InvalidOperationException("Cell coordinate did not round-trip.");
        sum += parsed.Row + parsed.Column;
    }
    return sum;
}

long Snapshot()
{
    using var snapshot = SpreadsheetDatabaseDriver.BuildSnapshot([snapshotSheet], new SpreadsheetSource("fixture.xlsx", 1, 1));
    var last = snapshot.Connection.Select(new DatabaseQuery("Data_Cells").Where("Address", "=", new DatabaseValue("J2001"))
        .Project(["Value", "Column", "RowTitle", "ColumnTitle"])).Single();
    if (!Equals(last.Values[0].Value, 200_110L) || !Equals(last.Values[1].Value, "J") ||
        !Equals(last.Values[2].Value, "200101") || !Equals(last.Values[3].Value, "Field10"))
        throw new InvalidOperationException("Snapshot metadata or cell value differs.");
    return snapshot.Connection.Count(new DatabaseQuery("Data")) + snapshot.Connection.Count(new DatabaseQuery("Data_Cells"));
}

void Measure(string name, Func<long> workload, long expected, int repetitions)
{
    if (selectedCase is not null && name != selectedCase) return;
    void Run()
    {
        if (workload() != expected) throw new InvalidOperationException($"Unexpected checksum for {name}.");
    }

    for (int warmup = 0; warmup < 3; warmup++) Run();
    var samples = new double[5];
    var allocations = new long[5];
    for (int sample = 0; sample < samples.Length; sample++)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        for (int iteration = 0; iteration < repetitions; iteration++) Run();
        samples[sample] = Stopwatch.GetElapsedTime(started).TotalMilliseconds / repetitions;
        allocations[sample] = (GC.GetAllocatedBytesForCurrentThread() - before) / repetitions;
    }
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        name, repetitions, checksum = expected, samples_ms = samples, allocated_bytes = allocations,
        median_ms = samples.Order().ElementAt(samples.Length / 2),
        median_allocated_bytes = allocations.Order().ElementAt(allocations.Length / 2)
    }));
}
