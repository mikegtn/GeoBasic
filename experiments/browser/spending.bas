' One form and one event handler for a desktop backend and the WebAssembly worker.
Import Data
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
    Public CountText As String
    Private basis As String
    Private descending As Boolean
    Private filtered As Boolean
    Private selected As String
    Private areas As GeoTable.Layer
    Private accepted As Data.Table
    Private adjusted As Data.Table
    Private current As SpendingView
    Private report As AreaReports.Result

    Public Sub New(features As JsonValue, accepted As Data.Table, adjusted As Data.Table, saved As String)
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
        Return JsonText(state)
    End Function

    Private Sub Detail()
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
        Me.report = AreaReports.AttachLayer(Me.areas, raw, Me.basis)
        Dim shown = Me.report.ByFeature
        If Me.filtered Then
            shown = shown.Filter(AddressOf CompleteOnly As Data.RowPredicate)
        End If
        Me.current = New SpendingView(shown.SortBy("amount_pence", Me.descending))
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
        Me.Detail()
    End Sub

    Public Sub Handle(window As UIWindow, evt As UIEvent)
        If evt.Kind = "Change" And evt.Name = "areas" Then
            If Me.Position <> evt.SelectedIndex Then
                Throw "Selection did not reach the bound model"
            End If
            Me.selected = Me.current.KeyAt(Me.Position)
            Me.Detail()
        ElseIf evt.Kind = "Click" Then
            Select Case evt.Name
                Case "accepted", "adjusted"
                    Me.basis = evt.Name
                Case "sort"
                    Me.descending = Not Me.descending
                Case "filter"
                    Me.filtered = Not Me.filtered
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
Dim features = JsonGet(ParseJson(InputText(browser, "experiments/geo/areas.geojson")), "features")
Dim accepted = Data.FromCsv(ParseCsv(InputText(browser, "experiments/geo/accepted.csv")))
Dim adjusted = Data.FromCsv(ParseCsv(InputText(browser, "experiments/geo/adjusted.csv")))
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
    window.Find("count").Bind(model, "CountText", "Text", False)
    window.Show()
    If browser Then
        Dim action = window.NextEvent(0)
        If action <> Nothing Then
            model.Handle(window, action)
        End If
        Print model.Save()
    ElseIf backend = "Headless" Then
        Print window.Find("identity").Text & " " & window.Find("amount").Text & " " & window.Find("coverage").Text
    Else
        While window.IsOpen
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
