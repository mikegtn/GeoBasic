using System.Security.Cryptography;
using GeoBasic.Core;

internal static class SpreadsheetM33ConnectionTests
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-spreadsheet-m33-");
        try
        {
            foreach (string extension in new[] { ".xlsx", ".ods" })
            {
                string path = Path.Combine(directory.FullName, "new" + extension);
                VerifyWorkbook(path);
                string malformed = Path.Combine(directory.FullName, "malformed" + extension);
                File.WriteAllText(malformed, "this is not a workbook");
                byte[] before = Hash(malformed);
                Reject(() => DatabaseDrivers.Open("Spreadsheet", malformed).Dispose());
                Check(before.SequenceEqual(Hash(malformed)), "Opening malformed existing files must preserve their bytes.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void VerifyWorkbook(string path)
    {
        string source = $"Data Source={path};Header Row=2";
        byte[] created;
        using (var db = DatabaseDrivers.Open("Spreadsheet", source))
        {
            var workbook = (ISpreadsheetDatabaseConnection)db;
            var bulk = (IDatabaseBatchInsertConnection)db;
            Check(File.Exists(path) && db.Tables().Contains("Sheet1"), "Opening a new workbook creates Sheet1.");
            Check(db.Count(new DatabaseQuery("Sheet1_Cells")) == 0, "Initial worksheet is empty.");
            created = Hash(path);

            db.BeginTransaction();
            workbook.CreateWorksheet("Discard", ["Name"]);
            workbook.FormatRange("Sheet1", "B2:C3", Style());
            Check(db.Tables().Contains("Discard"), "Staged worksheets are queryable.");
            Check(created.SequenceEqual(Hash(path)), "Staged structure and format do not rewrite the file.");
            db.RollbackTransaction();
            Check(!db.Tables().Contains("Discard") && created.SequenceEqual(Hash(path)), "Rolling back restores workbook structure and formats.");

            db.BeginTransaction();
            workbook.CreateWorksheet("Values & Formulas", ["Input", "Other", "Matrix", "Shared"]);
            var rows = new[] { Row(3, 2), Row(4, 3) };
            Check(bulk.InsertMany("Values_Formulas", rows, CancellationToken.None) == 2, "Batch insert creates both worksheet rows.");
            Check(db.Count(new DatabaseQuery("Values_Formulas")) == 2, "The transaction sees all inserted rows.");
            Reject(() => bulk.InsertMany("Values_Formulas", [Row(5, 8), Row(3, 7)], CancellationToken.None));
            Check(db.Count(new DatabaseQuery("Values_Formulas")) == 2, "Failure in a batch does not retain its earlier rows.");
            Reject(() => bulk.InsertMany("Values_Formulas", [Row(5, 8)], new CancellationToken(canceled: true)));
            Check(db.Count(new DatabaseQuery("Values_Formulas")) == 2, "Cancellation leaves the workbook unchanged.");

            db.Savepoint("nested");
            workbook.CreateWorksheet("Nested", []);
            workbook.SetArrayFormula("Values & Formulas", "C3:C4", "=A3:A4*2");
            workbook.FormatRange("Values & Formulas", "Z20:Z21", Style());
            Check(Equals(Read(db, "C4"), 6L), "Array members are calculated within a savepoint.");
            db.RollbackToSavepoint("nested");
            db.ReleaseSavepoint("nested");
            Check(!db.Tables().Contains("Nested") && !db.Exists(Cell("C4")), "Savepoint removes staged structure and array formulas.");

            Reject(() => workbook.CreateWorksheet("values & formulas", []));
            Reject(() => workbook.CreateWorksheet("Bad/Name", []));
            Reject(() => workbook.SetArrayFormula("Values & Formulas", "C4:C3", "=A3:A4*2"));
            workbook.SetSharedFormula("Values & Formulas", "D3:D4", "=$A3*10");
            workbook.SetArrayFormula("Values & Formulas", "C3:C4", "=A3:A4*2");
            Check(Equals(Read(db, "D3"), 20L) && Equals(Read(db, "D4"), 30L), "Shared formula translates mixed references.");
            Check(Equals(Read(db, "C3"), 4L) && Equals(Read(db, "C4"), 6L), "Array anchor and member are queryable.");
            Reject(() => workbook.SetSharedFormula("Values & Formulas", "C4:D4", "=2"));
            Reject(() => workbook.SetArrayFormula("Values & Formulas", "C4:C5", "=A4:A5"));
            Reject(() => workbook.ClearArrayFormula("Values & Formulas", "C3"));
            Reject(() => db.Update(Cell("C4"), Fields(("Value", 7L))));
            Reject(() => db.Delete(Cell("C3")));
            Reject(() => db.Delete(new DatabaseQuery("Values_Formulas").Where("_Row", "=", new DatabaseValue(4L))));
            Reject(() => db.Update(new DatabaseQuery("Values_Formulas").Where("_Row", "=", new DatabaseValue(4L)), Fields(("Matrix", 7L))));
            Check(db.Update(Cell("A4"), Fields(("Value", 7L))) == 1, "Array inputs can be edited.");
            Check(Equals(Read(db, "D4"), 70L) && Equals(Read(db, "C4"), 14L), "Both formula groups see updates to their inputs.");
            workbook.FormatRange("Values & Formulas", "A2:D2", Style());
            workbook.FormatRange("Values & Formulas", "Z20", Style());
            Check(!db.Exists(Cell("Z20")), "Formatting empty cells does not populate the data view.");
            Check(created.SequenceEqual(Hash(path)), "Workbook remains unchanged until commit.");
            db.CommitTransaction();
        }

        using (var db = DatabaseDrivers.Open("Spreadsheet", source))
        {
            var workbook = (ISpreadsheetDatabaseConnection)db;
            Check(db.Tables().Contains("Values_Formulas") && db.Columns("values_formulas").Contains("Matrix"),
                "Worksheet and its headers survive reopening.");
            Check(Equals(Read(db, "C4"), 14L) && Equals(Read(db, "D4"), 70L), "Array and shared calculations survive reopening.");
            Check(!db.Exists(Cell("Z20")) && !db.Exists(Cell("Z21")), "Styled blanks remain outside the data view.");
            Reject(() => db.Update(Cell("C4"), Fields(("Value", 7L))));
            byte[] before = Hash(path);
            workbook.FormatRange("Values & Formulas", "Z20", new Dictionary<string, string>());
            Check(before.SequenceEqual(Hash(path)), "Empty format options leave the workbook bytes unchanged.");
            db.Update(Cell("A4"), Fields(("Value", 7L)));
            Check(before.SequenceEqual(Hash(path)), "An unchanged value does not rewrite the workbook.");

            db.BeginTransaction();
            workbook.ClearArrayFormula("Values & Formulas", "C3:C4");
            Check(Read(db, "C3", "Formula") is null && Equals(Read(db, "C4"), 14L), "Clearing an array retains literal calculated values.");
            db.Update(Cell("C4"), Fields(("Value", 19L)));
            db.RollbackTransaction();
            Check(Equals(Read(db, "C4"), 14L) && before.SequenceEqual(Hash(path)), "Rollback restores array metadata and values.");
            Reject(() => db.Update(Cell("C4"), Fields(("Value", 7L))));
            workbook.SetArrayFormula("Values & Formulas", "C3:C4", "=A3:A4*3");
            Check(Equals(Read(db, "C4"), 21L), "Replacing an exact array group is allowed.");
            workbook.ClearArrayFormula("Values & Formulas", "C3:C4");
            db.Update(Cell("A4"), Fields(("Value", 9L)));
            Check(Equals(Read(db, "C4"), 21L), "Cleared array members are independent literal values.");
            db.Update(Cell("C4"), Fields(("Value", 23L)));
        }
        using var reopened = DatabaseDrivers.Open("Spreadsheet", source);
        Check(Equals(Read(reopened, "C3"), 6L) && Equals(Read(reopened, "C4"), 23L) &&
            Read(reopened, "C3", "Formula") is null && Equals(Read(reopened, "D4"), 90L),
            "Array removal and independent edited literals survive a final reopen.");
    }

    private static DatabaseQuery Cell(string address) =>
        new DatabaseQuery("Values_Formulas_Cells").Where("Address", "=", new DatabaseValue(address));

    private static object? Read(IDatabaseConnection db, string address, string column = "Value") =>
        db.Select(Cell(address).Project([column])).Single().Values[0].Value;

    private static IReadOnlyDictionary<string, DatabaseValue> Row(long row, long value) =>
        Fields(("_Row", row), ("Input", value));

    private static IReadOnlyDictionary<string, DatabaseValue> Fields(params (string Name, object? Value)[] fields) =>
        fields.ToDictionary(field => field.Name, field => new DatabaseValue(field.Value));

    private static IReadOnlyDictionary<string, string> Style() => new Dictionary<string, string>
    {
        ["Bold"] = "True",
        ["FillColor"] = "#DDEEFF"
    };

    private static byte[] Hash(string path) => SHA256.HashData(File.ReadAllBytes(path));

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or
            InvalidDataException or OperationCanceledException) { return; }
        throw new InvalidOperationException("Expected the spreadsheet operation to fail.");
    }
}
