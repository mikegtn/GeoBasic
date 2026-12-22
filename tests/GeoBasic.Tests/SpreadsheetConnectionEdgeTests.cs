using System.Security.Cryptography;
using GeoBasic.Core;

internal static class SpreadsheetConnectionEdgeTests
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-spreadsheet-edge-");
        try
        {
            foreach (string extension in new[] { ".xlsx", ".ods" })
            {
                string path = Path.Combine(directory.FullName, "edges" + extension);
                if (extension == ".xlsx") SpreadsheetDatabaseTests.WriteXlsx(path);
                else SpreadsheetDatabaseTests.WriteOds(path);
                string source = $"Data Source={path};Header Row=2";
                var originalHash = SHA256.HashData(File.ReadAllBytes(path));
                using (var db = DatabaseDrivers.Open("Spreadsheet", source))
                {
                    db.BeginTransaction();
                    Check(Equals(Read(db, "E3", "Value"), 26L), "Calculation during a read-only transaction.");
                    db.CommitTransaction();
                    Check(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "Read-only transaction did not rewrite workbook caches.");

                    var editor = (IDatabaseUiEditConnection)db;
                    Check(editor.CanEditColumn("Stations_Stops", "Platforms") && editor.CanEditColumn("Stations_Stops_Cells", "Formula"),
                        "Editable row and formula columns are advertised.");
                    Check(!editor.CanEditColumn("Stations_Stops_Cells", "RowTitle") && !editor.CanEditColumn("Stations_Stops", "_RowTitle"),
                        "Derived metadata cannot be edited.");
                    Check(editor.CanInsertColumn("Stations_Stops", "_Row") && editor.CanInsertColumn("Stations_Stops_Cells", "Address") &&
                        editor.CanInsertColumn("Stations_Stops_Cells", "Formula") && !editor.CanInsertColumn("Stations_Stops_Cells", "Kind") &&
                        !editor.CanInsertColumn("Stations_Stops", "_RowTitle"), "Only explicit record keys and writable cells may be inserted.");
                    Reject(() => db.Update(Cell("C3"), Values(("Row", new DatabaseValue(8L)))));
                    Reject(() => db.Insert("Stations_Stops_Cells", Values(("Address", new DatabaseValue("c3")), ("Value", new DatabaseValue(2L)))));
                    Reject(() => db.Delete(new DatabaseQuery("Stations_Stops_Cells")));
                    Reject(() => db.Update(Cell("C3").OrderBy("Address"), Values(("Value", new DatabaseValue(2L)))));
                    Reject(() => db.Delete(new DatabaseQuery("Stations_Stops_Cells").Where("UnknownColumn", "=", new DatabaseValue("UnknownColumn"))));

                    db.BeginTransaction();
                    Check(db.Update(Cell("C3"), Values(("Value", new DatabaseValue(7L)))) == 1, "Update a worksheet cell.");
                    Reject(() => db.InsertReturning("Stations_Stops_Cells",
                        Values(("Address", new DatabaseValue("J9")), ("Value", new DatabaseValue(25L))), ["UnknownColumn"]));
                    Check(!db.Exists(Cell("J9")) && Equals(Read(db, "E3", "Value"), 14L),
                        "A failed insert/returning leaves earlier statements intact and inserts nothing.");
                    Check(db.TransactionState == DatabaseTransactionState.Active, "A failed statement leaves its enclosing transaction usable.");
                    Check(db.Update(Cell("E3"), Values(("Formula", new DatabaseValue(null)))) == 1, "Remove formula preserving its latest value.");
                    Check(db.Update(Cell("C3"), Values(("Value", new DatabaseValue(null)))) == 1, "Explicit addressable empty cell.");
                    db.CommitTransaction();
                }
                using (var reopened = DatabaseDrivers.Open("Spreadsheet", source))
                {
                    Check(Read(reopened, "E3", "Formula") is null && Equals(Read(reopened, "E3", "Value"), 14L), "Cleared formula stays literal after reopening.");
                    Check(reopened.Exists(Cell("C3")) && Read(reopened, "C3", "Value") is null && Equals(Read(reopened, "C3", "Kind"), "Null"),
                        "A NULL edit remains an addressable cell after reopening.");
                    Check(reopened.Delete(Cell("C3")) == 1 && !reopened.Exists(Cell("C3")), "Delete removes the explicit blank without shifting coordinates.");
                }
                using var final = DatabaseDrivers.Open("Spreadsheet", source);
                Check(!final.Exists(Cell("C3")) && Equals(Read(final, "E3", "Value"), 14L), "Deleted cell stays absent and adjacent cells retain their addresses.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static DatabaseQuery Cell(string address) => new DatabaseQuery("Stations_Stops_Cells")
        .Where("Address", "=", new DatabaseValue(address));

    private static object? Read(IDatabaseConnection connection, string address, string column) =>
        connection.Select(Cell(address).Project([column])).Single().Values[0].Value;

    private static IReadOnlyDictionary<string, DatabaseValue> Values(params (string Name, DatabaseValue Value)[] values) =>
        values.ToDictionary(value => value.Name, value => value.Value);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or Microsoft.Data.Sqlite.SqliteException) { return; }
        throw new InvalidOperationException("Expected a spreadsheet write to be rejected.");
    }
}
