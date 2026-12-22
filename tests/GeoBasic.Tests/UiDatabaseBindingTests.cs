using System.Diagnostics;
using GeoBasic.Core;

internal static class UiDatabaseBindingTests
{
    internal static void RunSqlite()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-ui-database-");
        try { Run("SQLite", Path.Combine(directory.FullName, "ui.sqlite")); }
        finally { directory.Delete(recursive: true); }
    }

    internal static void Run(string driver, string source)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-ui-query-");
        try
        {
            string script = Path.Combine(directory.FullName, "ui.bas");
            string compiled = Path.ChangeExtension(script, ".blc");
            File.WriteAllText(script, Program);
            BasicEngine.CompileFile(script, compiled);
            foreach (string entry in new[] { script, compiled })
            {
                RunWithBackend(driver, source, entry, headless: false);
                if (driver == "SQLite") RunWithBackend(driver, source, entry, headless: true);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void RunWithBackend(string driver, string source, string entry, bool headless)
    {
        string table = "gb_ui_" + Guid.NewGuid().ToString("N")[..20];
        string backend = headless ? "Headless" : "DatabaseUI_" + Guid.NewGuid().ToString("N");
        QueryUiBackend? fixture = null;
        if (!headless)
            UiBackends.Register(backend, () => fixture = new QueryUiBackend(driver, source, table));
        try
        {
            using var input = new StringReader(string.Join("\n", driver, source, table, backend));
            using var output = new StringWriter();
            BasicEngine.RunFile(entry, output, input);
            if (output.ToString().ReplaceLineEndings("\n") != "database UI conformant\n")
                throw new InvalidOperationException($"{driver} {Path.GetExtension(entry)} database UI produced unexpected output: {output}");
            if (!headless && fixture?.SawExternalPoll != true)
                throw new InvalidOperationException("The backend did not receive the external update during NextEvent.");
            if (!headless && fixture?.SawSelectionReset != true)
                throw new InvalidOperationException("Shrinking query results did not clear the selection while preserving its acknowledgement revision.");
        }
        finally
        {
            using var cleanup = DatabaseDrivers.Open(driver, source);
            cleanup.ExecuteSql($"DROP TABLE IF EXISTS {table}", new Dictionary<string, DatabaseValue>());
        }
    }

    private sealed class QueryUiBackend(string driver, string source, string table) : IUiBackend
    {
        private UiWindowSnapshot? snapshot;
        private Stopwatch? waiting;
        private int updateCount;
        private int updatesOnWait;
        private bool externalWrite;
        private bool emitted;
        public bool SawExternalPoll { get; private set; }
        public bool SawSelectionReset { get; private set; }

        public void Open(UiWindowSnapshot window) => Update(window);

        public void Update(UiWindowSnapshot window)
        {
            snapshot = window;
            updateCount++;
            var grid = Find(window.Root, "table")!;
            var list = Find(window.Root, "list")!;
            var rows = grid.Rows!;
            var items = list.Items!;
            if (rows.Any(row => row.Contains("PROVISIONAL")) || items.Contains("PROVISIONAL"))
                throw new InvalidOperationException("The UI displayed uncommitted data.");
            if (externalWrite && !SawExternalPoll && rows.Count == 3 && items.Count == 3)
            {
                if (rows[2][1] != "External" || items[2] != "External")
                    throw new InvalidOperationException("The backend received incorrect query results.");
                if (Find(window.Root, "combo")!.Items!.Count != 2)
                    throw new InvalidOperationException("A zero-interval binding was periodically polled.");
                SawExternalPoll = true;
            }
            if (emitted && items.Count == 2 && list.SelectedIndex == -1 && list.SelectionRevision == 1)
                SawSelectionReset = true;
        }

        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (timeout == TimeSpan.Zero) return null;
            if (waiting is null)
            {
                waiting = Stopwatch.StartNew();
                updatesOnWait = updateCount;
            }
            if (SawExternalPoll && !emitted)
            {
                emitted = true;
                return new("Change", Find(snapshot!.Root, "list")!.Id, SelectedIndex: 2, SelectionRevision: 1);
            }
            cancellationToken.WaitHandle.WaitOne(timeout);
            cancellationToken.ThrowIfCancellationRequested();
            // Leave time for multiple unchanged polling reads. A subsequent
            // external connection writes while the event loop is still waiting.
            if (!externalWrite && waiting.Elapsed >= TimeSpan.FromMilliseconds(180))
            {
                if (updatesOnWait != updateCount)
                    throw new InvalidOperationException("Unchanged polling results caused a redundant toolkit update.");
                using var other = DatabaseDrivers.Open(driver, source);
                if (other.Insert(table, new Dictionary<string, DatabaseValue>
                    {
                        ["id"] = new(3L),
                        ["label"] = new("External")
                    }) != 1)
                    throw new InvalidOperationException("External connection did not insert the UI test row.");
                externalWrite = true;
            }
            return null;
        }

        public void Close() { }
        public void Dispose() { }
    }

    private static UiControlSnapshot? Find(UiControlSnapshot element, string name)
    {
        if (element.Name == name) return element;
        foreach (var child in element.Children)
            if (Find(child, name) is { } found) return found;
        return null;
    }

    private const string Program = """
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Class Choices
            Public Values As List(Of String)
        End Class
        Dim db = New Database(ReadLine(), ReadLine())
        Dim tableName = ReadLine()
        Dim backend = ReadLine()
        db.Open()
        db.CreateTable(New DBTable(tableName).Column("id", "Integer").Column("label", "String", True).PrimaryKey("id"))
        Dim allRows = New DBQuery(tableName)
        Dim displayRows = allRows.ProjectAs("id", "id").ProjectAs("label", "label")
        Dim gridQuery = New DBQuery("displayRows").With("displayRows", displayRows).ProjectAs("id", "Key").ProjectAs("label", "Title").OrderBy("id")
        Dim labelQuery = allRows.ProjectAs("label", "Title").OrderBy("id")
        Dim model = New Choices()
        model.Values = New List(Of String)()
        model.Values.Add("Local")
        Dim window = New UIWindow("Database UI", backend)
        window.LoadXml("<Window><DataGrid Name=""table""/><ListBox Name=""list""/><ComboBox Name=""combo""/></Window>")
        Dim grid = window.Find("table")
        Dim list = window.Find("list")
        Dim combo = window.Find("combo")
        list.Bind(model, "Values", "Items")
        grid.BindQuery(db, gridQuery, 0.05)
        list.BindQuery(db, labelQuery, Seconds(0.05))
        combo.BindQuery(db, labelQuery, 0)
        Check(grid.Columns[0] = "Key" And grid.Columns[1] = "Title", "empty query headings")
        Check(CsvRows(grid.Data) = 0 And CsvColumns(grid.Data) = 2, "rectangular empty table")
        Check(list.Items.Len() = 0 And combo.Items.Len() = 0, "empty query replaces ordinary binding")
        Dim rejected = False
        Try
            grid.BindQuery(db, allRows)
        Catch error
            rejected = True
        End Try
        Check(rejected, "wildcard projection rejected")
        rejected = False
        Try
            list.BindQuery(db, gridQuery)
        Catch error
            rejected = True
        End Try
        Check(rejected, "list rejects multiple columns")
        rejected = False
        Try
            grid.BindQuery(db, gridQuery, -1)
        Catch error
            rejected = True
        End Try
        Check(rejected, "negative polling interval rejected")
        Dim label = New UIElement("Label")
        rejected = False
        Try
            label.BindQuery(db, labelQuery)
        Catch error
            rejected = True
        End Try
        Check(rejected, "non-collection element rejects query binding")
        window.Show()
        Dim row = New Dictionary(Of String,DBValue)()
        row.Add("id", New DBValue(1))
        row.Add("label", New DBValue("First"))
        db.Insert(tableName, row)
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 0) = "1" And CsvCell(grid.Data, 0, 1) = "First", "same-connection grid refresh")
        Check(list.Items[0] = "First" And combo.Items[0] = "First", "same-connection list and combo refresh")
        Dim change = New Dictionary(Of String,DBValue)()
        change.Add("label", New DBValue("PROVISIONAL"))
        Try
            Transaction
                db.Update(allRows.Where("id", "=", New DBValue(1)), change)
                Throw "rollback"
            End Transaction
        Catch error
            Check(error.Message = "rollback", "rollback reached")
        End Try
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 1) = "First" And list.Items[0] = "First", "rolled-back data remains unchanged")
        rejected = False
        Try
            Transaction
                db.Update(allRows.Where("id", "=", New DBValue(1)), change)
                window.Refresh()
            End Transaction
        Catch error
            rejected = True
        End Try
        Check(rejected, "UI refresh rejected inside transaction")
        window.Refresh()
        Check(CsvCell(grid.Data, 0, 1) = "First" And list.Items[0] = "First", "rejected UI refresh rolls back database update")
        Transaction
            row["id"] = New DBValue(2)
            row["label"] = New DBValue(Nothing)
            db.Insert(tableName, row)
        End Transaction
        Dim initial = window.NextEvent(0)
        Check(initial = Nothing, "no initial event")
        Check(CsvRows(grid.Data) = 2 And CsvCell(grid.Data, 1, 1) = "", "committed null row")
        Check(list.Items.Len() = 2 And list.Items[1] = "" And combo.Items[1] = "", "committed null choice")
        If backend = "Headless" Then
            row["id"] = New DBValue(3)
            row["label"] = New DBValue("External")
            db.Insert(tableName, row)
            window.NextEvent(0)
        Else
            Dim changed = window.NextEvent(15)
            Check(changed <> Nothing, "external update did not reach waiting UI")
            Check(changed.Name = "list" And changed.SelectedIndex = 2 And list.SelectedText = "External", "query selection event")
        End If
        Check(CsvRows(grid.Data) = 3 And list.Items[2] = "External" And combo.Items[2] = "External", "event boundary refresh carries all committed rows")
        list.SelectedIndex = 2
        grid.SelectedIndex = 2
        combo.SelectedIndex = 2
        grid.Data = ParseCsv("Edited,Display")
        window.Refresh()
        Check(CsvRows(grid.Data) = 3 And db.Count(allRows) = 3, "display changes do not write to database")
        grid.SelectedIndex = 0
        db.Delete(allRows.Where("id", "=", New DBValue(3)))
        window.Refresh()
        Check(grid.SelectedIndex = 0 And combo.SelectedIndex = -1 And list.SelectedIndex = -1, "selection reconciled with row count")
        Check(db.Count(allRows) = 2, "selection is read-only")
        Check(grid.Unbind("Columns") And Not grid.Unbind("Data"), "either grid property unbinds the query")
        Check(list.Unbind("Items"), "list query unbound")
        combo.Bind(model, "Values", "Items")
        db.Close()
        window.Refresh()
        Check(CsvRows(grid.Data) = 2 And list.Items.Len() = 2 And combo.Items[0] = "Local", "unbind and ordinary rebind detach query")
        window.Close()
        Print "database UI conformant"
        """;
}
