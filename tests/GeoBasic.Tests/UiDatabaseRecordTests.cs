using GeoBasic.Core;

internal static class UiDatabaseRecordTests
{
    internal static void RunSqlite()
    {
        var temporary = Directory.CreateTempSubdirectory("geobasic-records-");
        try { Run("SQLite", Path.Combine(temporary.FullName, "records.sqlite")); }
        finally { temporary.Delete(recursive: true); }
    }

    internal static void Run(string driver, string source)
    {
        var temporary = Directory.CreateTempSubdirectory("geobasic-record-form-");
        try
        {
            string script = Path.Combine(temporary.FullName, "records.bas");
            string compiled = Path.ChangeExtension(script, ".blc");
            File.WriteAllText(script, Program);
            BasicEngine.CompileFile(script, compiled);
            foreach (string entry in new[] { script, compiled })
            {
                string suffix = Guid.NewGuid().ToString("N")[..16];
                string parents = "gb_parent_" + suffix, children = "gb_child_" + suffix;
                string backend = "RecordFixture_" + suffix;
                RecordBackend? fixture = null;
                UiBackends.Register(backend, () => fixture = new RecordBackend());
                try
                {
                    using var input = new StringReader(string.Join("\n", driver, source, parents, children, backend));
                    using var output = new StringWriter();
                    BasicEngine.RunFile(entry, output, input);
                    if (output.ToString().ReplaceLineEndings("\n") != "record UI conformant\n" || fixture?.Actions != 4)
                        throw new InvalidOperationException($"{driver} {Path.GetExtension(entry)} record UI produced: {output}");
                }
                finally
                {
                    using var cleanup = DatabaseDrivers.Open(driver, source);
                    cleanup.ExecuteSql($"DROP TABLE IF EXISTS {children}", new Dictionary<string, DatabaseValue>());
                    cleanup.ExecuteSql($"DROP TABLE IF EXISTS {parents}", new Dictionary<string, DatabaseValue>());
                }
            }
        }
        finally { temporary.Delete(recursive: true); }
    }

    private sealed class RecordBackend : IUiBackend
    {
        private UiControlSnapshot? grid;
        private UiControlSnapshot? label;
        private long? initialLabelRevision;
        public int Actions { get; private set; }
        public void Open(UiWindowSnapshot window) => Update(window);
        public void Update(UiWindowSnapshot window)
        {
            grid = Find(window.Root, "detail");
            label = Find(window.Root, "labelField");
            if (label is { Text: "Bath" }) initialLabelRevision ??= label.GridRevision;
            if (grid?.Rows?.Any(row => row.Contains("PROVISIONAL")) == true)
                throw new InvalidOperationException("A provisional record reached the native DataGrid.");
        }
        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (grid is null || Actions == 4) return null;
            Actions++;
            return Actions switch
            {
                1 => new("RowInsert", grid.Id, GridRevision: grid.GridRevision),
                2 => new("RowDelete", grid.Id, RowIndex: 0, GridRevision: grid.GridRevision),
                3 when label is not null && initialLabelRevision is long oldRevision =>
                    new("Change", label.Id, Text: "Stale Bath", GridRevision: oldRevision),
                4 when label is not null => new("Change", label.Id, Text: "New London draft", GridRevision: label.GridRevision),
                _ => throw new InvalidOperationException("The native form fixture did not receive its field snapshots.")
            };
        }
        public void Close() { }
        public void Dispose() { }
        private static UiControlSnapshot? Find(UiControlSnapshot element, string name)
        {
            if (element.Name == name) return element;
            foreach (var child in element.Children)
                if (Find(child, name) is { } result) return result;
            return null;
        }
    }

    private const string Program = """
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Sub AddParent(db As Database, tableName As String, id As Integer, name As String)
            Dim row = New Dictionary(Of String,DBValue)()
            row.Add("id", New DBValue(id))
            row.Add("name", New DBValue(name))
            db.Insert(tableName, row)
        End Sub
        Sub AddChild(db As Database, tableName As String, id As Integer, parentId As Integer, label As String)
            Dim row = New Dictionary(Of String,DBValue)()
            row.Add("id", New DBValue(id))
            row.Add("parent_id", New DBValue(parentId))
            row.Add("label", New DBValue(label))
            row.Add("active", New DBValue(False))
            db.Insert(tableName, row)
        End Sub
        Dim driver = ReadLine()
        Dim connection = ReadLine()
        Dim db = New Database(driver, connection)
        Dim parents = ReadLine()
        Dim children = ReadLine()
        Dim backend = ReadLine()
        db.Open()
        Dim parentSchema = New DBTable(parents).Column("id", "Integer").Column("name", "String").PrimaryKey("id")
        Dim childSchema = New DBTable(children).Column("id", "Integer").Column("parent_id", "Integer").Column("label", "String", False, 15).Column("active", "Boolean").PrimaryKey("id").ForeignKey("parent_id", parents, "id")
        db.CreateTable(parentSchema)
        db.CreateTable(childSchema)
        AddParent(db, parents, 1, "West")
        AddParent(db, parents, 2, "East")
        AddChild(db, children, 11, 1, "Bath")
        AddChild(db, children, 12, 1, "Bristol")
        AddChild(db, children, 21, 2, "London")
        Dim parentQuery = New DBQuery(parents).ProjectAs("id", "Key").ProjectAs("name", "Name").OrderBy("id")
        Dim childBase = New DBQuery(children)
        Dim childQuery = childBase.ProjectAs("id", "Key").ProjectAs("parent_id", "Parent").ProjectAs("label", "Label").ProjectAs("active", "Active").OrderBy("id")
        Dim bath = childBase.Where("id", "=", New DBValue(11))
        Dim window = New UIWindow("Records", backend)
        window.LoadXml("<Window><DataGrid Name=""master""/><DataGrid Name=""detail""/><StackPanel Name=""form""><TextBox Name=""keyField""/><TextBox Name=""labelField""/><CheckBox Name=""activeField""/></StackPanel></Window>")
        Dim master = window.Find("master")
        Dim detail = window.Find("detail")
        Dim form = window.Find("form")
        Dim keyField = window.Find("keyField")
        Dim labelField = window.Find("labelField")
        Dim activeField = window.Find("activeField")
        master.BindEditableQuery(db, parentQuery, parentSchema, Split("Name", ","), 0)
        detail.BindEditableQuery(db, childQuery, childSchema, Split("Label,Active", ","), 0)
        detail.BindDetail(master, Split("Key", ","), Split("parent_id", ","))
        Dim fields = New Dictionary(Of String,String)()
        fields.Add("keyField", "Key")
        fields.Add("labelField", "Label")
        fields.Add("activeField", "Active")
        form.BindForm(detail, fields)
        window.Show()
        Check(CsvRows(detail.Data) = 0 And form.FormMode = "Empty", "no master selection")
        master.SelectedIndex = 0
        window.Refresh()
        Check(CsvRows(detail.Data) = 2 And CsvCell(detail.Data, 0, 2) = "Bath", "master filters child rows")
        detail.SelectedIndex = 0
        window.Refresh()
        Check(form.FormMode = "Edit" And keyField.Text = "11" And Not keyField.Enabled And labelField.Text = "Bath" And Not activeField.Checked, "selected form record")
        labelField.Text = "Bath Spa"
        activeField.Checked = True
        Check(form.FormDirty, "form draft is dirty")
        window.Refresh()
        Check(labelField.Text = "Bath Spa" And activeField.Checked, "refresh preserves dirty form")
        Try
            Transaction
                Check(form.CommitForm(), "staged form edit")
                Check(db.SelectOne(Of String)(bath.Project(Split("label", ","))) = "Bath Spa", "provisional DB edit")
                Check(CsvCell(detail.Data, 0, 2) = "Bath", "committed grid remains stable")
                Throw "rollback form"
            End Transaction
        Catch err
            Check(err.Message = "rollback form", "form rollback")
        End Try
        window.Refresh()
        Check(form.FormDirty And CsvCell(detail.Data, 0, 2) = "Bath", "rollback keeps draft")
        Transaction
            Check(form.CommitForm(), "commit form retry")
        End Transaction
        window.Refresh()
        form.ReloadForm()
        Check(Not form.FormDirty And labelField.Text = "Bath Spa" And activeField.Checked, "committed form reload")
        labelField.Text = "Pinned Bath"
        master.SelectedIndex = 1
        window.Refresh()
        detail.SelectedIndex = 0
        window.Refresh()
        Check(form.FormDirty And keyField.Text = "11" And labelField.Text = "Pinned Bath", "dirty draft stays with original row after master change")
        Check(form.CommitForm(), "pinned form saves original row")
        window.Refresh()
        form.ReloadForm()
        Check(labelField.Text = "London" And db.SelectOne(Of String)(bath.Project(Split("label", ","))) = "Pinned Bath", "pinned save leaves new selection unchanged")
        master.SelectedIndex = 0
        window.Refresh()
        detail.SelectedIndex = 0
        window.Refresh()
        form.ReloadForm()
        Dim add = window.NextEvent(0)
        Check(add <> Nothing And add.Kind = "RowInsert", "native row insert proposal")
        form.BeginInsert(add)
        Check(form.FormMode = "Insert" And keyField.Enabled, "insert mode permits new key")
        keyField.Text = "13"
        labelField.Text = "Weston"
        activeField.Checked = True
        Transaction
            Check(form.CommitForm(), "insert form")
        End Transaction
        window.Refresh()
        form.ReloadForm()
        Check(db.Count(childBase.Where("parent_id", "=", New DBValue(1))) = 3 And CsvRows(detail.Data) = 3, "new detail inherits selected master key")
        Dim invalidInsert = detail.ProposeInsert()
        Dim wrong = New Dictionary(Of String,DBValue)()
        wrong.Add("Key", New DBValue(14))
        wrong.Add("Parent", New DBValue(2))
        wrong.Add("Label", New DBValue("Wrong parent"))
        wrong.Add("Active", New DBValue(False))
        Dim rejected = False
        Try
            detail.InsertRecord(invalidInsert, wrong)
        Catch err
            rejected = True
        End Try
        Check(rejected And db.Count(childBase) = 4, "detail insert cannot override relationship")
        Dim remove = window.NextEvent(0)
        Check(remove <> Nothing And remove.Kind = "RowDelete" And remove.RowIndex = 0, "native row delete proposal")
        Try
            Transaction
                Check(detail.DeleteRecord(remove), "delete in transaction")
                Check(db.Count(childBase) = 3, "provisional deletion")
                Throw "rollback delete"
            End Transaction
        Catch err
            Check(err.Message = "rollback delete", "delete rollback")
        End Try
        window.Refresh()
        Check(CsvRows(detail.Data) = 3, "delete rollback restores data")
        Check(detail.DeleteRecord(remove), "confirmed native delete")
        window.Refresh()
        Check(db.Count(childBase) = 3 And CsvRows(detail.Data) = 2, "delete committed")
        master.SelectedIndex = 1
        window.Refresh()
        Check(CsvRows(detail.Data) = 1 And CsvCell(detail.Data, 0, 2) = "London", "master changes detail")
        detail.SelectedIndex = 0
        window.Refresh()
        form.ReloadForm()
        Check(labelField.Text = "London", "detail form follows selection")
        Dim staleText = window.NextEvent(0)
        Check(staleText = Nothing And labelField.Text = "London" And Not form.FormDirty, "stale native form input must not edit a different selected row")
        Dim currentText = window.NextEvent(0)
        Check(currentText <> Nothing And currentText.Kind = "Change" And labelField.Text = "New London draft" And form.FormDirty, "current native form input creates a draft")
        form.ReloadForm()
        Check(labelField.Text = "London" And Not form.FormDirty, "reload discards the native draft")
        Dim staleDelete = detail.ProposeDelete(0)
        Dim newer = New Dictionary(Of String,DBValue)()
        newer.Add("label", New DBValue("London Euston"))
        db.Update(childBase.Where("id", "=", New DBValue(21)), newer)
        rejected = False
        Try
            detail.DeleteRecord(staleDelete)
        Catch err
            rejected = True
        End Try
        Check(rejected And db.Exists(childBase.Where("id", "=", New DBValue(21))), "stale delete protects newer row")
        Dim standaloneGrid = New UIElement("DataGrid", "standaloneGrid")
        standaloneGrid.Visible = False
        window.Root.Add(standaloneGrid)
        standaloneGrid.BindEditableQuery(db, parentQuery, parentSchema, Split("Name", ","), 0)
        standaloneGrid.SelectedIndex = 0
        Dim standalone = New UIElement("StackPanel", "standaloneForm")
        Dim standaloneName = New UIElement("TextBox", "standaloneName")
        standalone.Add(standaloneName)
        window.Root.Add(standalone)
        Dim standaloneFields = New Dictionary(Of String,String)()
        standaloneFields.Add("standaloneName", "Name")
        standalone.BindForm(standaloneGrid, standaloneFields)
        Check(standaloneName.Text = "West" And standalone.FormMode = "Edit", "form can work with a hidden master grid")
        standaloneName.Text = "Western"
        Check(standalone.CommitForm(), "standalone database form saves selected row")
        window.Refresh()
        standalone.ReloadForm()
        Check(standaloneName.Text = "Western" And Not standalone.FormDirty, "standalone form refresh")
        window.Close()
        db.Close()
        Print "record UI conformant"
        """;
}
