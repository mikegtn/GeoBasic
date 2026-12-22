using GeoBasic.Core;

internal static class UiEditableDatabaseTests
{
    internal static void RunSqlite()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-ui-edits-");
        try { Run("SQLite", Path.Combine(directory.FullName, "edit.sqlite")); }
        finally { directory.Delete(recursive: true); }
    }

    internal static void Run(string driver, string source)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-ui-edit-program-");
        try
        {
            string script = Path.Combine(directory.FullName, "edits.bas");
            string compiled = Path.ChangeExtension(script, ".blc");
            File.WriteAllText(script, Program);
            BasicEngine.CompileFile(script, compiled);
            foreach (string entry in new[] { script, compiled })
            {
                string table = "gb_edit_" + Guid.NewGuid().ToString("N")[..20];
                string backend = "EditFixture_" + Guid.NewGuid().ToString("N");
                EditBackend? fixture = null;
                UiBackends.Register(backend, () => fixture = new EditBackend());
                try
                {
                    using var input = new StringReader(string.Join("\n", driver, source, table, backend));
                    using var output = new StringWriter();
                    BasicEngine.RunFile(entry, output, input);
                    if (output.ToString().ReplaceLineEndings("\n") != "editable UI conformant\n" || fixture?.Sent != true)
                        throw new InvalidOperationException($"{driver} {Path.GetExtension(entry)} did not complete editable UI conformance: {output}");
                }
                finally
                {
                    using var cleanup = DatabaseDrivers.Open(driver, source);
                    cleanup.ExecuteSql($"DROP TABLE IF EXISTS {table}", new Dictionary<string, DatabaseValue>());
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class EditBackend : IUiBackend
    {
        private UiControlSnapshot? grid;
        private long firstRevision;
        private bool staleSent;
        public bool Sent { get; private set; }
        public void Open(UiWindowSnapshot window) => Update(window);
        public void Update(UiWindowSnapshot window)
        {
            grid = window.Root.Children[0];
            foreach (var row in grid.Rows!)
                if (row.Contains("PROVISIONAL")) throw new InvalidOperationException("A provisional edit reached the toolkit.");
        }
        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (Sent)
            {
                if (staleSent) return null;
                staleSent = true;
                return new("CellEdit", grid!.Id, "Stale native edit", RowIndex: 0, ColumnIndex: 2, GridRevision: firstRevision);
            }
            Sent = true;
            if (grid?.EditableColumns?.SequenceEqual([2, 3, 4]) != true)
                throw new InvalidOperationException("Incorrect editable column metadata.");
            firstRevision = grid.GridRevision;
            return new("CellEdit", grid.Id, "Edited", RowIndex: 0, ColumnIndex: 2, GridRevision: grid.GridRevision);
        }
        public void Close() { }
        public void Dispose() { }
    }

    private const string Program = """
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Dim driver = ReadLine()
        Dim connection = ReadLine()
        Dim db = New Database(driver, connection)
        Dim tableName = ReadLine()
        Dim backend = ReadLine()
        db.Open()
        Dim schema = New DBTable(tableName).Column("region", "String", False, 5).Column("id", "Integer").Column("label", "String", False, 15).Column("qty", "Integer").Column("note", "String?").PrimaryKey(Split("region,id", ",")).Unique(Split("label", ","))
        db.CreateTable(schema)
        Dim values = New Dictionary(Of String,DBValue)()
        values.Add("region", New DBValue("West"))
        values.Add("id", New DBValue(1))
        values.Add("label", New DBValue("Original"))
        values.Add("qty", New DBValue(3))
        values.Add("note", New DBValue(""))
        db.Insert(tableName, values)
        values["region"] = New DBValue("East")
        values["label"] = New DBValue("Other")
        db.Insert(tableName, values)
        Dim original = New DBQuery(tableName)
        Dim west = original.Where("region", "=", New DBValue("West")).Where("id", "=", New DBValue(1))
        Dim query = original.ProjectAs("region", "Region").ProjectAs("id", "Key").ProjectAs("label", "Name").ProjectAs("qty", "Quantity").ProjectAs("note", "Note").OrderBy("region", True)
        Dim window = New UIWindow("Editable database", backend)
        window.LoadXml("<Window><DataGrid Name=""table""/></Window>")
        Dim grid = window.Find("table")
        Dim rejected = False
        Try
            grid.BindEditableQuery(db, original.ProjectAs("label", "Name"), schema, Split("Name", ","))
        Catch err
            rejected = True
        End Try
        Check(rejected, "missing key projection")
        rejected = False
        Try
            grid.BindEditableQuery(db, query, schema, Split("Key,Name", ","))
        Catch err
            rejected = True
        End Try
        Check(rejected, "key cannot be editable")
        grid.BindEditableQuery(db, query, schema, Split("Name,Quantity,Note", ","), 0)
        Check(grid.Editable And grid.EditableColumns[0] = "Name", "binding metadata")
        window.Show()
        Dim edit = window.NextEvent(1)
        Check(edit <> Nothing And edit.Kind = "CellEdit" And edit.RowIndex = 0 And edit.ColumnIndex = 2 And edit.ColumnName = "Name", "native edit event")
        Check(edit.Text = "Edited" And edit.OldText = "Original" And edit.OldValue.ToStr() = "Original", "old and proposed values")
        Check(db.SelectOne(Of String)(west.Project(Split("label", ","))) = "Original", "proposal is read-only")
        Check(grid.CommitEdit(edit), "committed cell edit")
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 2) = "Edited", "new committed value refreshed")
        Check(db.SelectOne(Of String)(original.Where("region", "=", New DBValue("East")).Project(Split("label", ","))) = "Other", "composite key isolates row")
        rejected = False
        Try
            window.NextEvent(1)
        Catch err
            rejected = True
        End Try
        Check(rejected, "stale native row-index event rejected")
        Dim quantity = grid.ProposeEdit(0, 3, "9")
        Dim label = grid.ProposeEdit(0, 2, "PROVISIONAL")
        Try
            Transaction
                Check(grid.CommitEdit(quantity), "transaction quantity edit")
                Check(grid.CommitEdit(label), "transaction label edit")
                Check(db.SelectOne(Of Integer)(west.Project(Split("qty", ","))) = 9, "visible inside transaction")
                Check(CsvCell(grid.Data, 0, 2) = "Edited", "grid remains committed")
                Throw "rollback"
            End Transaction
        Catch err
            Check(err.Message = "rollback", "transaction exception")
        End Try
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 3) = "3" And CsvCell(grid.Data, 0, 2) = "Edited", "rollback all cell edits")
        Transaction
            Check(grid.CommitEdit(quantity), "retry after rollback")
            Try
                Transaction
                    Check(grid.CommitEdit(label), "nested edit")
                    Throw "nested"
                End Transaction
            Catch err
                Check(err.Message = "nested", "nested rollback")
            End Try
        End Transaction
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 3) = "9" And CsvCell(grid.Data, 0, 2) = "Edited", "savepoint rollback leaves outer edit")
        Dim invalid = grid.ProposeEdit(0, 2, "Other")
        Dim valid = grid.ProposeEdit(0, 3, "11")
        Transaction
            rejected = False
            Try
                grid.CommitEdit(invalid)
            Catch err
                rejected = True
            End Try
            Check(rejected, "database constraint validation inside transaction")
            Check(grid.CommitEdit(valid), "caught cell error preserves transaction usability")
        End Transaction
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 2) = "Edited" And CsvCell(grid.Data, 0, 3) = "11", "constraint failure is atomic")
        rejected = False
        Try
            grid.CommitEdit(grid.ProposeEdit(0, 3, "not a number"))
        Catch err
            rejected = True
        End Try
        Check(rejected, "invalid integer validation")
        rejected = False
        Try
            grid.CommitEdit(grid.ProposeEdit(0, 2, "this exceeds the maximum length"))
        Catch err
            rejected = True
        End Try
        Check(rejected, "string length validation")
        Dim note = grid.ProposeEdit(0, 4, "")
        Check(grid.CommitEdit(note, New DBValue(Nothing)), "typed NULL override")
        window.Refresh()
        Check(db.SelectOne(Of String?)(west.Project(Split("note", ","))) = Nothing, "empty string distinguished from NULL")
        Check(Not grid.CommitEdit(grid.ProposeEdit(0, 3, "11")), "no-op edit")
        Dim stale = grid.ProposeEdit(0, 2, "Stale")
        Dim changed = New Dictionary(Of String,DBValue)()
        changed.Add("label", New DBValue("Fresh"))
        Dim other = New Database(driver, connection)
        other.Open()
        other.Update(west, changed)
        other.Close()
        rejected = False
        Try
            grid.CommitEdit(stale)
        Catch err
            rejected = True
        End Try
        Check(rejected And db.SelectOne(Of String)(west.Project(Split("label", ","))) = "Fresh", "optimistic conflict preserves newer value")
        window.Refresh()
        Dim previousBinding = grid.ProposeEdit(0, 2, "Replaced")
        grid.BindQuery(db, query)
        Check(Not grid.Editable, "ordinary query disables editing")
        rejected = False
        Try
            grid.CommitEdit(previousBinding)
        Catch err
            rejected = True
        End Try
        Check(rejected, "old binding event rejected")
        window.Close()
        db.Close()
        Print "editable UI conformant"
        """;
}
