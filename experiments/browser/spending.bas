' One form and one event handler for a desktop backend and the WebAssembly worker.
Import Data
Import Map
Import "../geo/Thematic.bas"
Import "../geo/GeoTable.bas"
Import "../geo/AreaReports.bas"

Function Pounds(pence As Decimal) As String
    Return "£" & FormatNumber(pence / 100D, "N2")
End Function

Function AmountText(item As Data.Row) As String
    If Not item.BooleanValue("Matched") Then
        Return "—"
    End If
    Return Pounds(ToDecimal(item.IntegerValue("amount_pence")))
End Function

Function CoverageText(item As Data.Row) As String
    If Not item.BooleanValue("Matched") Then
        Return "No observation"
    End If
    If item.Text("coverage_status") = "incomplete" Then
        Return "Incomplete"
    End If
    Return "Complete"
End Function

Function CompleteOnly(item As Data.Row) As Boolean
    Return item.BooleanValue("Matched") And item.Text("coverage_status") = "complete"
End Function

' Format a typed table at the UI boundary. The same immutable rows back selection.
Class SpendingView Implements Data.ITableView
    Private rows As Data.Table

    Public Sub New(source As Data.Table)
        Me.rows = source
    End Sub

    Public ReadOnly Property Headings As String[]
        Get
            Return Split("Authority|Expenditure|Coverage", "|")
        End Get
    End Property

    Public ReadOnly Property Cells As CsvTable
        Get
            Dim cells = CsvCreate(3)
            For i As Integer = 0 To Me.rows.RowCount - 1
                Dim item = Me.rows.Row(i)
                Dim fields = New String[3]
                fields[0] = item.Text("authority_code")
                fields[1] = AmountText(item)
                fields[2] = CoverageText(item)
                cells = CsvAppendRow(cells, fields)
            Next
            Return cells
        End Get
    End Property

    Public Function KeyAt(index As Integer) As String
        If index < 0 Or index >= Me.rows.RowCount Then
            Throw "Invalid selection in the current view"
        End If
        Return Me.rows.Row(index).Text("authority_code")
    End Function

    Public Function Position(key As String) As Integer
        For i As Integer = 0 To Me.rows.RowCount - 1
            If Me.KeyAt(i) = key Then
                Return i
            End If
        Next
        Return -1
    End Function
End Class

Class Review
    Public Position As Integer
    Public Identity As String
    Public Amount As String
    Public Coverage As String
    Public Note As String
    Public Total As String
    Public Unmatched As String
    Public InputTotal As String
    Public CountText As String
    Private basis As String
    Private descending As Boolean
    Private filtered As Boolean
    Private selected As String
    Private extra As Boolean
    Private thematicLayer As Thematic.Layer
    Private view As MapView
    Private polygons As MapLayer
    Private legend As UICanvas
    Private areas As GeoTable.Layer
    Private accepted As CsvTable
    Private adjusted As CsvTable
    Private current As SpendingView
    Private report As AreaReports.Result

    Public Sub New(features As JsonValue, accepted As CsvTable, adjusted As CsvTable, saved As String)
        Me.areas = AreaReports.Prepare(features)
        Me.accepted = accepted
        Me.adjusted = adjusted
        If saved = "" Then
            Me.basis = "accepted"
            Me.descending = True
            Me.selected = Me.areas.UniqueInterior(6.5D, 5.5D)
        Else
            Dim state = ParseJson(saved)
            Me.basis = JsonString(JsonGet(state, "basis"))
            Me.descending = JsonBool(JsonGet(state, "descending"))
            Me.extra = JsonBool(JsonGet(state, "extra"))
            Me.filtered = JsonBool(JsonGet(state, "filtered"))
            Me.selected = JsonString(JsonGet(state, "selected"))
        End If
    End Sub

    ' Only the worker holds this state. The page can submit a control event.
    Public Function Save() As String
        Dim state = JsonSet(JsonObject(), "basis", JsonFromString(Me.basis))
        state = JsonSet(state, "descending", JsonFromBool(Me.descending))
        state = JsonSet(state, "filtered", JsonFromBool(Me.filtered))
        state = JsonSet(state, "selected", JsonFromString(Me.selected))
        state = JsonSet(state, "extra", JsonFromBool(Me.extra))
        Return JsonText(state)
    End Function

    Public Sub AttachMap(window As UIWindow, collection As JsonValue)
        Me.view = Map.Create(400, 300)
        Me.view.SetProjection("EPSG:4326")
        Me.view.Background = "#F4F7F3"
        Me.polygons = Me.view.AddGeoJson("Reporting authorities", collection)
        Me.view.FitBounds(0, 0, 8, 6)
        window.Find("drawing").Canvas = Me.view.Canvas
        Me.legend = New UICanvas(400, 80)
        window.Find("legend").Canvas = Me.legend
    End Sub

    Public Function Presentation() As String
        Return JsonText(Me.thematicLayer.Presentation(Me.selected, Me.basis))
    End Function

    Private Sub Detail()
        If Me.view <> Nothing Then
            Me.thematicLayer.Paint(Me.view, Me.polygons, Me.selected)
        End If
        If Me.selected = "" Then
            Me.Identity = "No selection"
            Me.Amount = "—"
            Me.Coverage = "—"
            Me.Note = "Select a reporting authority to inspect its expenditure."
            Return
        End If
        Dim item = Me.report.Geography.RowByKey(Me.selected)
        Me.Identity = item.Text("authority_code")
        Me.Amount = AmountText(item)
        Me.Coverage = CoverageText(item)
        Dim message = "This report includes an amount for every payment."
        If Not item.BooleanValue("Matched") Then
            message = "This report has no observation for the area. Its expenditure is unknown."
        ElseIf item.Text("coverage_status") = "incomplete" Then
            message = "Coverage is incomplete. The subtotal includes only priced payments."
            If item.IntegerValue("rejection_count") = 1 Then
                message = "One payment has no recorded amount. The subtotal excludes it."
            End If
        End If
        Me.Note = message
    End Sub

    Public Sub Bind(window As UIWindow)
        Dim raw = Me.accepted
        If Me.basis = "adjusted" Then
            raw = Me.adjusted
        End If
        ' Keep this reconciliation control outside the original LA-Spend reports.
        window.Find("control").Text = "Add £12.50 unmatched"
        If Me.extra Then
            Dim fields = Split("TEST-X,2025-04-01,2025-12-01,2025-12-31," & Me.basis & ",1250,complete,0", ",")
            raw = CsvAppendRow(raw, fields)
            window.Find("control").Text = "Remove £12.50 unmatched"
        End If
        Me.report = AreaReports.AttachLayer(Me.areas, Data.FromCsv(raw), Me.basis)
        Dim shown = Me.report.ByFeature
        If Me.filtered Then
            shown = shown.Filter(AddressOf CompleteOnly As Data.RowPredicate)
        End If
        shown = shown.SortBy("amount_pence", Me.descending)
        Me.current = New SpendingView(shown)
        Me.thematicLayer = New Thematic.Layer(Me.report, shown)
        If Me.legend <> Nothing Then
            Me.thematicLayer.PaintLegend(Me.legend)
        End If
        Dim grid = window.Find("areas")
        Data.BindTable(grid, Me.current)
        Me.Position = Me.current.Position(Me.selected)
        If Me.Position < 0 Then
            Me.selected = ""
        End If
        window.Find("accepted").Enabled = Me.basis <> "accepted"
        window.Find("adjusted").Enabled = Me.basis <> "adjusted"
        window.Find("sort").Text = "Highest first"
        If Not Me.descending Then
            window.Find("sort").Text = "Lowest first"
        End If
        window.Find("filter").Text = "Complete only"
        If Me.filtered Then
            window.Find("filter").Text = "Show all"
        End If
        Me.CountText = $"{shown.RowCount} of {Me.report.ByFeature.RowCount} authorities"
        Me.Total = Pounds(Me.report.Mapped)
        Me.Unmatched = Pounds(Me.report.Unmatched)
        Me.InputTotal = Pounds(Me.report.InputTotal)
        Me.Detail()
    End Sub

    Public Sub Handle(window As UIWindow, evt As UIEvent)
        If evt.Kind = "Change" And evt.Name = "areas" Then
            If Me.Position <> evt.SelectedIndex Then
                Throw "Selection did not reach the bound model"
            End If
            Me.selected = Me.current.KeyAt(Me.Position)
            Me.Detail()
        ElseIf evt.Kind = "Click" And evt.Name = "drawing" Then
            If evt.X = Nothing Or evt.Y = Nothing Then
                Return
            End If
            Me.selected = Me.thematicLayer.Hit(ToInt(evt.X), ToInt(evt.Y))
            Me.Position = Me.current.Position(Me.selected)
            Me.Detail()
        ElseIf evt.Kind = "Click" Then
            Select Case evt.Name
                Case "accepted", "adjusted"
                    Me.basis = evt.Name
                Case "sort"
                    Me.descending = Not Me.descending
                Case "filter"
                    Me.filtered = Not Me.filtered
                Case "control"
                    Me.extra = Not Me.extra
                Case "export"
                    Dim path = window.ShowDialog("SaveFile", "Export full report", Me.basis & ".csv")
                    If path <> "" Then
                        WriteCsv(path, Me.thematicLayer.ExportTable(Me.basis))
                    End If
                    Return
                Case "refresh"
                    ' Rebuild from the same immutable input tables.
                Case Else
                    Return
            End Select
            Me.Bind(window)
        End If
        window.Refresh()
    End Sub
End Class

Function InputText(browser As Boolean, path As String) As String
    If browser Then
        Return JsonString(ParseJson(ReadLine()))
    End If
    Return ReadText(path)
End Function

Dim backend = "Headless"
Dim args = Arguments()
If args.Length > 0 Then
    backend = args[0]
End If
Dim browser = backend = "Browser"
Dim collection = ParseJson(InputText(browser, "experiments/geo/areas.geojson"))
Dim features = JsonGet(collection, "features")
Dim accepted = ParseCsv(InputText(browser, "experiments/geo/accepted.csv"))
Dim adjusted = ParseCsv(InputText(browser, "experiments/geo/adjusted.csv"))
Dim markup = InputText(browser, "experiments/browser/spending.xml")
Dim saved = ""
If browser Then
    saved = ReadLine()
End If
Dim model = New Review(features, accepted, adjusted, saved)
Dim window = New UIWindow("Spending by authority", backend)
Try
    window.LoadXml(markup)
    If browser Then
        window.Find("close").Visible = False
        window.Find("export").Visible = False
    ElseIf backend = "Headless" Then
        window.Find("mapPanel").Visible = False
        window.Find("export").Visible = False
    Else
        model.AttachMap(window, collection)
    End If
    model.Bind(window)
    ' The grid writes its selection to Position before the Change event.
    ' Other controls read the model when the form refreshes.
    window.Find("areas").Bind(model, "Position", "SelectedIndex", True)
    window.Find("identity").Bind(model, "Identity", "Text", False)
    window.Find("amount").Bind(model, "Amount", "Text", False)
    window.Find("coverage").Bind(model, "Coverage", "Text", False)
    window.Find("note").Bind(model, "Note", "Text", False)
    window.Find("total").Bind(model, "Total", "Text", False)
    window.Find("unmatched").Bind(model, "Unmatched", "Text", False)
    window.Find("inputTotal").Bind(model, "InputTotal", "Text", False)
    window.Find("count").Bind(model, "CountText", "Text", False)
    window.Show()
    If browser Then
        Dim action = window.NextEvent(0)
        If action <> Nothing Then
            model.Handle(window, action)
        End If
        Print model.Save()
        Print model.Presentation()
    ElseIf backend = "Headless" Then
        Print window.Find("identity").Text & " " & window.Find("amount").Text & " " & window.Find("coverage").Text
    Else
        While window.IsOpen
            If backend = "ReviewTest" Then
                Print model.Presentation()
            End If
            Dim evt = window.NextEvent()
            If evt = Nothing Then
                Continue While
            End If
            If evt.Kind = "Close" Or evt.Name = "close" Then
                Exit While
            End If
            model.Handle(window, evt)
        End While
    End If
Finally
    window.Close()
End Try
