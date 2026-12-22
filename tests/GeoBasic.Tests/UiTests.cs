using GeoBasic.Core;

internal static class UiTests
{
    public static void RichControls()
    {
        var name = "UIRich_" + Guid.NewGuid().ToString("N");
        UiSnapshotFixture? fixture = null;
        UiBackends.Register(name, () => fixture = new UiSnapshotFixture());
        string source = $$"""
            Class Station
                Public Name As String
                Public Distance As Integer
            End Class
            Class Model
                Public Choices As List(Of String)
                Public Stations As List(Of Station)
                Public Headers As List(Of String)
                Public TableData As CsvTable
                Private stored As Integer
                Public Property Selection As Integer
                    Get
                        Return Me.stored
                    End Get
                    Set
                        If Value <> 0 Then
                            Me.stored = Value
                        End If
                    End Set
                End Property
            End Class
            Type RowValue
                Label As String
                Count As Integer
            End Type
            Class RecordModel
                Public Rows As RowValue[]
            End Class
            Dim model = New Model()
            model.Choices = New List(Of String)()
            model.Choices.Add("Bath")
            model.Choices.Add("Bristol")
            model.Stations = New List(Of Station)()
            Dim station = New Station()
            station.Name = "Bristol"
            station.Distance = 42
            model.Stations.Add(station)
            model.Headers = New List(Of String)()
            model.Headers.Add("Name")
            model.Headers.Add("Distance")
            model.TableData = ParseCsv("Bristol,42")
            model.Selection = -1
            Dim window = New UIWindow("Rich form", "{{name}}")
            window.LoadXml("<Window><MenuBar><Menu Text=""File""><MenuItem Name=""quit"" Text=""Exit""/><Separator/></Menu></MenuBar><Grid Name=""grid"" Spacing=""12""><ListBox Name=""list"" Row=""0"" Column=""0""/><ComboBox Name=""choice"" Row=""0"" Column=""1""/><DataGrid Name=""table"" Row=""1"" ColumnSpan=""2"" Columns=""Name|Distance""/></Grid></Window>")
            Dim list = window.Find("list")
            Dim choice = window.Find("choice")
            Dim table = window.Find("table")
            Dim projected = New UIElement("ComboBox", "projected")
            projected.Row = 2
            window.Find("grid").Add(projected)
            projected.BindItems(model, "Stations", "Name")
            list.Bind(model, "Choices", "Items")
            choice.Bind(model, "Choices", "Items")
            list.Bind(model, "Selection", "SelectedIndex", True)
            choice.Bind(model, "Selection", "SelectedIndex", True)
            table.Bind(model, "Headers", "Columns")
            table.BindRows(model, "Stations")
            Dim direct = New UIElement("DataGrid", "direct")
            direct.Row = 3
            window.Find("grid").Add(direct)
            direct.Bind(model, "Headers", "Columns")
            direct.Bind(model, "TableData", "Data")
            window.Show()
            Print CsvCell(table.Data, 0, 1)
            Print window.Find("grid").Spacing
            Print table.ColumnSpan
            Dim changed = window.NextEvent(1)
            Print changed.SelectedIndex
            Print changed.Text
            Print model.Selection
            Print choice.SelectedText
            station.Name = "Bristol Temple Meads"
            window.Refresh()
            Print CsvCell(table.Data, 0, 0)
            Print projected.Items[0]
            Dim rejected = window.NextEvent(1)
            Print rejected.SelectedIndex
            Print list.SelectedIndex
            Dim clicked = window.NextEvent(1)
            Print clicked.Kind
            Print clicked.Name
            Print window.ShowDialog("Confirm", "Exit", "Close the window?")
            direct.SelectedIndex = 0
            table.SelectedIndex = 0
            model.Headers.RemoveAt(0)
            model.TableData = ParseCsv("42")
            window.Refresh()
            Print CsvCell(table.Data, 0, 0)
            Print CsvCell(direct.Data, 0, 0)
            Print direct.SelectedIndex
            Print table.SelectedIndex
            model.Stations.Clear()
            model.TableData = ParseCsv("")
            window.Refresh()
            Print direct.SelectedIndex
            Print table.SelectedIndex
            window.Close()
            Dim records = New RecordModel()
            records.Rows = New RowValue[1]
            records.Rows[0].Label = "record"
            records.Rows[0].Count = 17
            Dim recordGrid = New UIElement("DataGrid")
            Dim headers = New String[2]
            headers[0] = "Label"
            headers[1] = "Count"
            recordGrid.Columns = headers
            recordGrid.BindRows(records, "Rows")
            Print CsvCell(recordGrid.Data, 0, 1)
            """;
        var directory = Directory.CreateTempSubdirectory("geobasic-rich-ui-");
        try
        {
            var sourcePath = Path.Combine(directory.FullName, "form.bas");
            File.WriteAllText(sourcePath, source);
            var compiled = Path.ChangeExtension(sourcePath, ".blc");
            foreach (bool bytecode in new[] { false, true })
            {
                if (bytecode) BasicEngine.CompileFile(sourcePath, compiled);
                using var output = new StringWriter();
                BasicEngine.RunFile(bytecode ? compiled : sourcePath, output);
                string[] expected = ["42", "12", "2", "1", "Bristol", "1", "Bristol", "Bristol Temple Meads",
                    "Bristol Temple Meads", "0", "1", "Click", "quit", "Yes", "42", "42", "0", "0", "-1", "-1", "17"];
                if (!output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).SequenceEqual(expected))
                    throw new Exception($"Unexpected rich UI result: {output}");
                if (fixture is null || !fixture.Snapshots.Any(snapshot =>
                    Find(snapshot.Root, "table")?.Rows?[0][0] == "Bristol Temple Meads" &&
                    Find(snapshot.Root, "choice")?.SelectedIndex == 1 &&
                    Find(snapshot.Root, "list") is { SelectedIndex: 1, SelectionRevision: 2 }))
                    throw new Exception("Rich UI snapshot did not carry bound rows and selection.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class UiSnapshotFixture : IUiBackend
    {
        public List<UiWindowSnapshot> Snapshots { get; } = [];
        private readonly Queue<UiBackendEvent> events = [];
        public void Open(UiWindowSnapshot snapshot)
        {
            Snapshots.Add(snapshot);
            events.Enqueue(new("Change", Find(snapshot.Root, "list")!.Id, SelectedIndex: 1, SelectionRevision: 1));
            events.Enqueue(new("Change", Find(snapshot.Root, "list")!.Id, SelectedIndex: 0, SelectionRevision: 2));
            events.Enqueue(new("Click", Find(snapshot.Root, "quit")!.Id));
        }
        public void Update(UiWindowSnapshot snapshot) => Snapshots.Add(snapshot);
        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken) =>
            events.TryDequeue(out var result) ? result : null;
        public string ShowDialog(UiDialogRequest request) => request.Kind == "Confirm" ? "Yes" : "OK";
        public void Close() { }
        public void Dispose() { }
    }

    public static void ModelAndBinding()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-ui-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "view.xml"), """
                <Window Title="Loaded view" Width="400" Height="250" xmlns="urn:geobasic:ui">
                  <StackPanel Name="panel" Orientation="Vertical">
                    <Label Name="label" Text="Loading" />
                    <TextBox Name="entry" />
                    <CheckBox Name="flag" Text="Flag" />
                    <Button Name="save">Save</Button>
                  </StackPanel>
                </Window>
                """);
            foreach (bool compiled in new[] { false, true })
            {
                string backendName = "UITest_" + Guid.NewGuid().ToString("N");
                FixtureBackend? backend = null;
                UiBackends.Register(backendName, () => backend = new FixtureBackend());
                string sourcePath = Path.Combine(directory.FullName, "main.bas");
                string compiledPath = Path.ChangeExtension(sourcePath, ".blc");
                string layoutPath = Path.Combine(directory.FullName, "view.xml").Replace('\\', '/');
                File.WriteAllText(sourcePath, $$"""
                    Class Person
                        Private stored As String
                        Public Flag As Boolean
                        Public LastEvent As String
                        Public Property Name As String
                            Get
                                Return Me.stored
                            End Get
                            Set
                                Me.stored = UCase(Value)
                            End Set
                        End Property
                        Public Sub Receive(value As UIEvent)
                            Me.LastEvent = value.Kind & ":" & value.Name
                        End Sub
                    End Class
                    Dim page = New UIWindow("Before", "{{backendName}}")
                    page.LoadFile("{{layoutPath}}")
                    page.Width = 520
                    Print page.Title
                    Print page.Width
                    Print page.Root.Children[0].Name
                    Dim extra = New UIElement("Label", "extra")
                    extra.Text = "Extra"
                    page.Add(extra)
                    Print page.Find("extra").Text
                    Print page.Root.Remove(extra)
                    Dim person = New Person()
                    person.Name = "initial"
                    page.Find("label").Bind(person, "Name")
                    page.Find("entry").Bind(person, "Name", True)
                    page.Find("flag").Bind(person, "Flag", "Checked", True)
                    page.Show()
                    Print page.IsOpen
                    Print page.Find("label").Text
                    Dim edit = page.NextEvent(Seconds(1))
                    Print edit.Kind
                    Print edit.Target.Name
                    Print edit.Text
                    Print person.Name
                    Print page.Find("label").Text
                    Dim check = page.NextEvent(1)
                    Print check.Checked
                    Print person.Flag
                    Wait(page.NextEvent(1.0) As UIEvent, person.Receive, Seconds(2))
                    Print person.LastEvent
                    Dim closed = page.NextEvent()
                    Print closed.Kind
                    Print closed.Target = Nothing
                    Print Not page.IsOpen
                    Print page.NextEvent(0) = Nothing
                    page.Close()
                    """);
                if (compiled) BasicEngine.CompileFile(sourcePath, compiledPath);
                using var output = new StringWriter();
                BasicEngine.RunFile(compiled ? compiledPath : sourcePath, output);
                var actual = output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                string[] expected = ["Loaded view", "520", "panel", "Extra", "True", "True", "INITIAL", "Change",
                    "entry", "changed", "CHANGED", "CHANGED", "True", "True", "Click:save", "Close", "True", "True", "True"];
                if (!actual.SequenceEqual(expected)) throw new InvalidOperationException("Unexpected UI output: " + output);
                if (backend is null || backend.Opens != 1 || backend.Disposals != 1 ||
                    !backend.Snapshots.Any(snapshot => Find(snapshot.Root, "entry")!.Text == "CHANGED") ||
                    !backend.Snapshots.Any(snapshot => Find(snapshot.Root, "flag")!.Checked))
                    throw new InvalidOperationException("UI toolkit adapter did not receive bound updates or close exactly once.");
            }
            AsyncDuringUiWait(directory.FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void AsyncDuringUiWait(string directory)
    {
        string gatePath = Path.Combine(directory, "ui-gate.txt");
        string backendName = "UITestAsync_" + Guid.NewGuid().ToString("N");
        UiBackends.Register(backendName, () => new AsyncFixtureBackend(gatePath));
        using var output = new StringWriter();
        BasicEngine.Run($$"""
            Class Controller
                Public Value As String
                Public Function Work() As String
                    While Not FileExists("{{gatePath.Replace('\\', '/')}}")
                    End While
                    Return "complete"
                End Function
                Public Sub Finished(value As String)
                    Me.Value = value
                End Sub
            End Class
            Dim controller = New Controller()
            Dim window = New UIWindow("Async", "{{backendName}}")
            Dim button = New UIElement("Button", "status")
            window.Add(button)
            button.Bind(controller, "Value")
            window.Show()
            Async(controller.Work() As String, controller.Finished)
            Dim item = window.NextEvent(5)
            Print item.Kind
            Print button.Text
            window.Close()
            """, output);
        if (!output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).SequenceEqual(new[] { "Click", "complete" }))
            throw new InvalidOperationException("Async completion was not delivered during UI event waiting.");
    }

    public static void DiagnosticsAndModules()
    {
        ExpectCheckError("Dim element = New UIElement(1)", "String");
        ExpectCheckError("Dim item = New UIEvent()", "directly");
        ExpectCheckError("Dim item As UIElement\nitem.Name = \"new\"", "read-only");
        ExpectCheckError("Dim window As UIWindow\nDim result = window.NextEvent(\"bad\")", "timeout");
        ExpectCheckError("Dim item As UIElement\nitem.Bind(1, \"Name\")", "class or interface");
        ExpectCheckError("Dim item As UIEvent\nitem.Kind = \"Click\"", "read-only");
        ExpectRunError("Dim item = New UIElement(\"unknown\")", "Unknown UI element");
        ExpectRunError("Dim panel = New UIElement(\"Panel\")\npanel.Add(panel)", "cycle");
        ExpectRunError("Dim panel = New UIElement(\"Panel\")\npanel.Add(New UIElement(\"Label\", \"same\"))\npanel.Add(New UIElement(\"Button\", \"SAME\"))", "Duplicate");
        ExpectRunError("Dim window = New UIWindow(\"test\", \"invalid\")\nwindow.Show()", "not registered");
        ExpectRunError("Dim window = New UIWindow(\"test\", \"Headless\")\nwindow.LoadXml(\"<!DOCTYPE Window><Window/>\")", "markup");
        ExpectRunError("Class Model\n    Private name As String\nEnd Class\nDim item = New UIElement(\"TextBox\")\nitem.Bind(New Model(), \"name\")", "public readable");
        ExpectRunError("Class Model\n    Public count As Integer\nEnd Class\nDim item = New UIElement(\"TextBox\")\nitem.Bind(New Model(), \"count\")", "requires");
        ExpectRunError("Class Model\n    Public ReadOnly Property Name As String\n        Get\n            Return \"name\"\n        End Get\n    End Property\nEnd Class\nDim item = New UIElement(\"TextBox\")\nitem.Bind(New Model(), \"Name\", True)", "read-only");
        ExpectRunError("Class Model\n    Public Name As String\nEnd Class\nDim item = New UIElement(\"Label\")\nitem.Bind(New Model(), \"Name\", True)", "Two-way");
        ExpectCheckError("Dim item = New UIElement(\"ListBox\")\nitem.SelectedText = \"updated\"", "read-only");
        ExpectRunError("Dim window = New UIWindow(\"Test\", \"Headless\")\nwindow.ShowDialog(\"Message\", \"Test\")", "Show the UI window");
        ExpectRunError("Dim item = New UIElement(\"Grid\")\nitem.RowSpan = 0", "grid coordinates");
        ExpectRunError("Dim window = New UIWindow(\"Test\", \"Headless\")\nwindow.LoadXml(\"<Window><Grid><MenuBar/></Grid></Window>\")", "direct child");
        ExpectRunError("Dim bar = New UIElement(\"MenuBar\")\nbar.Add(New UIElement(\"Button\"))", "cannot be added");
        ExpectRunError("Class Model\n    Public Rows As String[]\nEnd Class\nDim grid = New UIElement(\"DataGrid\")\ngrid.Columns = New String[1]\ngrid.BindRows(New Model(), \"Rows\")", "requires an array or List of class");

        var directory = Directory.CreateTempSubdirectory("geobasic-ui-modules-");
        try
        {
            string module = Path.Combine(directory.FullName, "Forms.bas");
            string entry = Path.Combine(directory.FullName, "main.bas");
            File.WriteAllText(module, """
                Module Forms
                Function CreateLabel(name As String, text As String) As UIElement
                    Dim label = New UIElement("Label", name)
                    label.Text = text
                    Return label
                End Function
                End Module
                """);
            File.WriteAllText(entry, """
                Import Forms
                Function Identity(Of T As Class)(value As T) As T
                    Return value
                End Function
                Dim window = New UIWindow("Example", "Headless")
                window.Add(Identity(Forms.CreateLabel("message", "Compiled UI")))
                window.Show()
                Print window.Find("MESSAGE").Text
                Print window.NextEvent(0) = Nothing
                window.Close()
                """);
            BasicEngine.CompileFile(module, Path.ChangeExtension(module, ".blc"));
            File.Delete(module);
            BasicEngine.CompileFile(entry, Path.ChangeExtension(entry, ".blc"));
            File.Delete(entry);
            using var output = new StringWriter();
            BasicEngine.RunFile(Path.ChangeExtension(entry, ".blc"), output);
            if (!output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).SequenceEqual(new[] { "Compiled UI", "True" }))
                throw new InvalidOperationException("Compiled UI module did not work without source.");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static UiControlSnapshot? Find(UiControlSnapshot root, string name)
    {
        if (root.Name == name) return root;
        foreach (var child in root.Children)
            if (Find(child, name) is { } found) return found;
        return null;
    }

    private sealed class FixtureBackend : IUiBackend
    {
        public int Opens { get; private set; }
        public int Disposals { get; private set; }
        public List<UiWindowSnapshot> Snapshots { get; } = [];
        private readonly Queue<UiBackendEvent> events = [];

        public void Open(UiWindowSnapshot window)
        {
            Opens++;
            Snapshots.Add(window);
            events.Enqueue(new UiBackendEvent("Change", Find(window.Root, "entry")!.Id, "changed"));
            events.Enqueue(new UiBackendEvent("Change", Find(window.Root, "flag")!.Id, Checked: true));
            events.Enqueue(new UiBackendEvent("Click", Find(window.Root, "save")!.Id));
            events.Enqueue(new UiBackendEvent("Close"));
        }

        public void Update(UiWindowSnapshot window) => Snapshots.Add(window);
        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return events.TryDequeue(out var item) ? item : null;
        }
        public void Close() { }
        public void Dispose() { Disposals++; Close(); }
    }

    private sealed class AsyncFixtureBackend(string gatePath) : IUiBackend
    {
        private readonly System.Collections.Concurrent.BlockingCollection<UiBackendEvent> events = new();
        private bool released, emitted;
        public void Open(UiWindowSnapshot window) { }
        public void Update(UiWindowSnapshot window)
        {
            if (!emitted && Find(window.Root, "status") is { Text: "complete" } button)
            {
                emitted = true;
                events.Add(new UiBackendEvent("Click", button.Id));
            }
        }
        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (!released)
            {
                released = true;
                File.WriteAllText(gatePath, "ready");
            }
            return events.TryTake(out var item, (int)Math.Ceiling(timeout.TotalMilliseconds), cancellationToken) ? item : null;
        }
        public void Close() => events.CompleteAdding();
        public void Dispose() { Close(); events.Dispose(); }
    }

    private static void ExpectCheckError(string source, string message)
    {
        try { BasicEngine.Check(source); }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected UI diagnostic '{message}'.");
    }

    private static void ExpectRunError(string source, string message)
    {
        using var output = new StringWriter();
        try { BasicEngine.Run(source, output); }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected UI runtime error '{message}'.");
    }
}
