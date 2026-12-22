using System.Security.Cryptography;
using GeoBasic.Core;

internal static class SpreadsheetWritableTests
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-writable-workbooks-");
        try
        {
            string script = Path.Combine(directory.FullName, "writable.bas");
            string compiled = Path.ChangeExtension(script, ".blc");
            File.WriteAllText(script, Program);
            BasicEngine.CompileFile(script, compiled);
            foreach (string extension in new[] { ".xlsx", ".ods" })
            {
                string transactionFile = Path.Combine(directory.FullName, "transaction" + extension);
                CreateFixture(transactionFile);
                VerifyTransactions(transactionFile);
                foreach (string entry in new[] { script, compiled })
                {
                    string workbook = Path.Combine(directory.FullName, Path.GetExtension(entry)[1..] + extension);
                    CreateFixture(workbook);
                    using var input = new StringReader(Source(workbook));
                    using var output = new StringWriter();
                    BasicEngine.RunFile(entry, output, input);
                    Check(output.ToString().ReplaceLineEndings("\n") == "writable workbook conformant\n", output.ToString());
                    var persisted = SpreadsheetWorkbookReader.Read(workbook).Single(sheet => sheet.Name == "Stations & Stops");
                    var formula = persisted.Cells.Single(cell => cell.Row == 3 && cell.Column == 5).Value;
                    Check(Equals(formula.Value.Value, 51L) && formula.Formula?.Contains("C3", StringComparison.Ordinal) == true,
                        "The committed formula and recalculated cache must survive reopening the package.");
                    Check(persisted.Cells.Any(cell => cell.Row == 8 && cell.Column == 7 && Equals(cell.Value.Value.Value, 8L)),
                        "Inserted formula cell and cache must be stored on disk.");
                    using var reopened = DatabaseDrivers.Open("Spreadsheet", Source(workbook));
                    Check(CellValue(reopened, "E3") == 51 && CellValue(reopened, "G8") == 8, "Workbook can be reopened after source/bytecode edits.");
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string Source(string path) => $"Data Source={path};Header Row=2";

    private static void CreateFixture(string path)
    {
        if (Path.GetExtension(path) == ".xlsx") SpreadsheetDatabaseTests.WriteXlsx(path);
        else SpreadsheetDatabaseTests.WriteOds(path);
    }

    private static byte[] Hash(string path) => SHA256.HashData(File.ReadAllBytes(path));

    private static long CellValue(IDatabaseConnection db, string address) => (long)db.Select(
        new DatabaseQuery("Stations_Stops_Cells").Where("Address", "=", new DatabaseValue(address)).Project(["Value"]))
        .Single().Values[0].Value!;

    private static void UpdatePlatforms(IDatabaseConnection db, long platforms) => Check(db.Update(
        new DatabaseQuery("Stations_Stops").Where("_Row", "=", new DatabaseValue(3L)),
        new Dictionary<string, DatabaseValue> { ["Platforms"] = new(platforms) }) == 1, "Exactly one worksheet row is updated.");

    private static void VerifyTransactions(string path)
    {
        byte[] before = Hash(path);
        using (var db = DatabaseDrivers.Open("Spreadsheet", Source(path)))
        {
            Check(db.SupportsTransactions && db.SupportsSavepoints, "Workbook supports transactions and savepoints.");
            db.BeginTransaction();
            UpdatePlatforms(db, 15);
            Check(CellValue(db, "E3") == 30, "Transaction sees its recalculated formulas.");
            Check(before.SequenceEqual(Hash(path)), "A staged edit must not change the file.");
            db.Savepoint("nested");
            UpdatePlatforms(db, 20);
            Check(CellValue(db, "E3") == 40, "Savepoint sees new dependent values.");
            db.RollbackToSavepoint("nested");
            db.ReleaseSavepoint("nested");
            Check(CellValue(db, "E3") == 30, "Savepoint restores values and formulas.");
            db.RollbackTransaction();
            Check(CellValue(db, "E3") == 26 && before.SequenceEqual(Hash(path)), "Full rollback preserves original workbook bytes.");
            UpdatePlatforms(db, 14);
            Check(CellValue(db, "E3") == 28 && !before.SequenceEqual(Hash(path)), "Implicit edit persists and recalculates.");
        }

        // An independently opened connection must never overwrite a workbook
        // that another connection changed while its transaction was staged.
        using var first = DatabaseDrivers.Open("Spreadsheet", Source(path));
        using var second = DatabaseDrivers.Open("Spreadsheet", Source(path));
        first.BeginTransaction();
        UpdatePlatforms(first, 15);
        UpdatePlatforms(second, 16);
        byte[] latest = Hash(path);
        bool conflict = false;
        try { first.CommitTransaction(); }
        catch (Exception error) when (error is InvalidOperationException or DatabaseCommitRolledBackException or IOException) { conflict = true; }
        Check(conflict && latest.SequenceEqual(Hash(path)), "A stale connection cannot overwrite another commit.");
        if (first.TransactionState == DatabaseTransactionState.Active) first.RollbackTransaction();
        using var updated = DatabaseDrivers.Open("Spreadsheet", Source(path));
        Check(CellValue(updated, "E3") == 32, "Newer commit retained.");
        var cells = new DatabaseQuery("Stations_Stops_Cells");
        var explicitNull = cells.Where("Address", "=", new DatabaseValue("B3"));
        Check(updated.Update(explicitNull, new Dictionary<string, DatabaseValue> { ["Value"] = new(null) }) == 1,
            "An explicit NULL can retain a physical cell record.");
        var formula = cells.Where("Address", "=", new DatabaseValue("E3"));
        Check(updated.Update(formula, new Dictionary<string, DatabaseValue> { ["Formula"] = new(null) }) == 1,
            "A formula can be replaced by its last evaluated literal.");
        UpdatePlatforms(updated, 17);
        Check(CellValue(updated, "E3") == 32, "Removing a formula removes its dependency.");
        var returningValues = new Dictionary<string, DatabaseValue> { ["Address"] = new("Z9"), ["Value"] = new(42L) };
        before = Hash(path);
        bool rejected = false;
        try { updated.InsertReturning("Stations_Stops_Cells", returningValues, ["MissingColumn"]); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && before.SequenceEqual(Hash(path)) &&
            !updated.Exists(cells.Where("Address", "=", new DatabaseValue("Z9"))), "A failed returning projection rolls back its insertion.");
        using var reopened = DatabaseDrivers.Open("Spreadsheet", Source(path));
        var nullRecord = reopened.Select(explicitNull.Project(["Value", "Kind"])).Single();
        Check(nullRecord.Values[0].Value is null && Equals(nullRecord.Values[1].Value, "Null"), "Explicit NULL persists across reopening.");
        Check(reopened.Select(formula.Project(["Formula"])).Single().Values[0].Value is null && CellValue(reopened, "E3") == 32,
            "Cleared formula persists as literal.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private const string Program = """
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Dim db = New Database("Spreadsheet", ReadLine())
        db.Open()
        Check(db.SupportsTransactions And db.SupportsSavepoints And db.SupportsFormulaEvaluation, "workbook capabilities")
        Dim rows = New DBQuery("Stations_Stops")
        Dim cells = New DBQuery("Stations_Stops_Cells")
        Dim first = rows.Where("_Row", "=", New DBValue(3))
        Dim calculated = cells.Where("Address", "=", New DBValue("E3")).Project(Split("Value", ","))
        Dim change = New Dictionary(Of String,DBValue)()
        change.Add("Platforms", New DBValue(15))
        Try
            Transaction
                db.Update(first, change)
                db.Recalculate()
                Check(db.SelectOne(Of Integer)(calculated) = 30, "staged calculation")
                Throw "rollback"
            End Transaction
        Catch err
            Check(err.Message = "rollback", "rollback reached")
        End Try
        Check(db.SelectOne(Of Integer)(calculated) = 26, "rollback restores formula result")
        Dim window = New UIWindow("Spreadsheet", "Headless")
        window.LoadXml("<Window><DataGrid Name=""rows""/><DataGrid Name=""formulas""/><StackPanel Name=""form""><TextBox Name=""nameField""/><TextBox Name=""platformField""/></StackPanel></Window>")
        Dim grid = window.Find("rows")
        Dim formulas = window.Find("formulas")
        Dim form = window.Find("form")
        Dim rowSchema = New DBTable("Stations_Stops").Column("_Row", "Integer").Column("Platforms", "Integer?").Column("E", "Integer?").Column("Station_Name", "String").PrimaryKey("_Row")
        Dim rowQuery = first.ProjectAs("_Row", "Row").ProjectAs("Platforms", "Platforms").ProjectAs("E", "Total").ProjectAs("Station_Name", "Station")
        grid.BindEditableQuery(db, rowQuery, rowSchema, Split("Platforms,Station", ","))
        Dim cellSchema = New DBTable("Stations_Stops_Cells").Column("Address", "String").Column("Formula", "String?").Column("Value", "Integer?").Column("Kind", "String").PrimaryKey("Address")
        Dim formulaQuery = cells.Where("Address", "=", New DBValue("E3")).Project(Split("Address,Formula,Value,Kind", ","))
        Dim metadataSchema = New DBTable("Stations_Stops_Cells").Column("Address", "String").Column("Kind", "String").PrimaryKey("Address")
        Dim rejected = False
        Try
            formulas.BindEditableQuery(db, cells.Project(Split("Address,Kind", ",")), metadataSchema, Split("Kind", ","))
        Catch err
            rejected = True
        End Try
        Check(rejected, "derived spreadsheet metadata is read-only")
        formulas.BindEditableQuery(db, formulaQuery, cellSchema, Split("Formula", ","))
        window.Show()
        Dim edit = grid.ProposeEdit(0, 1, "16")
        Transaction
            Check(grid.CommitEdit(edit), "grid cell write")
            Check(db.SelectOne(Of Integer)(calculated) = 32, "formula updates in transaction")
            Check(CsvCell(grid.Data, 0, 2) = "26", "grid remains committed during transaction")
        End Transaction
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 2) = "32" And CsvCell(formulas.Data, 0, 2) = "32", "both grids refresh recalculated values")
        grid.SelectedIndex = 0
        Dim fields = New Dictionary(Of String,String)()
        fields.Add("nameField", "Station")
        fields.Add("platformField", "Platforms")
        form.BindForm(grid, fields)
        window.Find("nameField").Text = "Bristol TM"
        window.Find("platformField").Text = "17"
        Transaction
            Check(form.CommitForm(), "form writes multiple workbook cells")
        End Transaction
        window.Refresh()
        form.ReloadForm()
        Check(Not form.FormDirty And CsvCell(grid.Data, 0, 3) = "Bristol TM", "committed form")
        Check(formulas.CommitEdit(formulas.ProposeEdit(0, 1, "=C3*3")), "formula edit through DataGrid")
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 2) = "51" And CsvCell(formulas.Data, 0, 2) = "51", "cross-binding formula recalculation")
        Dim newRow = New Dictionary(Of String,DBValue)()
        newRow.Add("_Row", New DBValue(8))
        newRow.Add("Code", New DBValue("PAD"))
        newRow.Add("Station_Name", New DBValue("Paddington"))
        newRow.Add("Platforms", New DBValue(7))
        Check(db.Insert("Stations_Stops", newRow) = 1, "insert spreadsheet row")
        Dim cellForm = New UIElement("StackPanel", "cellForm")
        Dim addressField = New UIElement("TextBox", "addressField")
        Dim formulaField = New UIElement("TextBox", "formulaField")
        Dim kindField = New UIElement("TextBox", "kindField")
        cellForm.Add(addressField)
        cellForm.Add(formulaField)
        cellForm.Add(kindField)
        window.Add(cellForm)
        Dim cellFields = New Dictionary(Of String,String)()
        cellFields.Add("addressField", "Address")
        cellFields.Add("formulaField", "Formula")
        cellFields.Add("kindField", "Kind")
        cellForm.BindForm(formulas, cellFields)
        cellForm.BeginInsert(formulas.ProposeInsert())
        Check(addressField.Enabled And formulaField.Enabled And Not kindField.Enabled, "insert form protects derived metadata")
        addressField.Text = "G8"
        formulaField.Text = "=C8+1"
        Check(cellForm.CommitForm(), "insert formula by address through form")
        Dim inserted = cells.Where("Address", "=", New DBValue("G8")).Project(Split("Value", ","))
        Check(db.SelectOne(Of Integer)(inserted) = 8, "new formula evaluates")
        Dim discard = New Dictionary(Of String,DBValue)()
        discard.Add("Address", New DBValue("H8"))
        discard.Add("Value", New DBValue("discard"))
        Check(db.Insert("Stations_Stops_Cells", discard) = 1, "insert literal cell by address")
        Dim disposable = cells.Where("Address", "=", New DBValue("H8"))
        Check(db.Delete(disposable) = 1 And Not db.Exists(disposable), "delete cell without shifting other addresses")
        Try
            Transaction
                Check(db.Delete(rows.Where("_Row", "=", New DBValue(8))) = 1, "delete physical worksheet row")
                Throw "restore row"
            End Transaction
        Catch err
            Check(err.Message = "restore row", "delete rollback")
        End Try
        Check(db.SelectOne(Of Integer)(inserted) = 8, "deleted cells restored on rollback")
        db.Recalculate()
        window.Close()
        db.Close()
        Print "writable workbook conformant"
        """;
}
