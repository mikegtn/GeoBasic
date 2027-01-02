' A reporting layer bound to one typed join. All renderers, the legend and the
' export use the same coverage rules. A selection only changes the outline.
Module Thematic
    Import Data
    Import Map
    Import "AreaReports.bas"

    Function Band(status As String, pence As Integer) As String
        If status = "incomplete" Then
            Return "incomplete"
        End If
        If status <> "complete" Then
            Throw "Unrecognised coverage"
        End If
        If pence = 0 Then
            Return "zero"
        ElseIf pence < 0 Then
            Return "net credit"
        ElseIf pence < 100000 Then
            Return "below 1000 GBP"
        End If
        Return "at least 1000 GBP"
    End Function

    Function Category(item As Data.Row) As String
        If Not item.BooleanValue("Matched") Then
            Return "no observation"
        End If
        Return Band(item.Text("coverage_status"), item.IntegerValue("amount_pence"))
    End Function

    Function Money(item As Data.Row) As String
        If Not item.BooleanValue("Matched") Then
            Return ""
        End If
        Return ToStr(item.IntegerValue("amount_pence"))
    End Function

    Function Title(category As String) As String
        Select Case category
            Case "at least 1000 GBP"
                Return "£1,000 or more"
            Case "below 1000 GBP"
                Return "Below £1,000"
            Case "zero"
                Return "Zero"
            Case "net credit"
                Return "Net credit"
            Case "incomplete"
                Return "Incomplete"
            Case "no observation"
                Return "No observation"
        End Select
        Throw "Unknown legend band"
    End Function

    Class Palette
        Public Colours As Dictionary(Of String, String)
        Public Bands As List(Of String)

        Private Sub Add(name As String, colour As String)
            Me.Bands.Add(name)
            Me.Colours.Add(name, colour)
        End Sub

        Public Sub New()
            Me.Colours = New Dictionary(Of String, String)()
            Me.Bands = New List(Of String)()
            Me.Add("incomplete", "#F2AD45")
            Me.Add("no observation", "#CED5DB")
            Me.Add("zero", "#FFFFFF")
            Me.Add("net credit", "#B69BD9")
            Me.Add("below 1000 GBP", "#7DC8B2")
            Me.Add("at least 1000 GBP", "#146C66")
        End Sub
    End Class

    ' ByFeature determines drawing order. The current grid view determines
    ' membership, never feature identity. Keep the original report for export.
    Class Layer
        Private report As AreaReports.Result
        Private palette As Palette
        Private counts As Dictionary(Of String, Integer)
        Private shown As Dictionary(Of String, Boolean)

        Public Sub New(report As AreaReports.Result, visible As Data.Table)
            Me.report = report
            Me.palette = New Palette()
            Me.counts = New Dictionary(Of String, Integer)()
            Me.shown = New Dictionary(Of String, Boolean)()
            For Each name In Me.palette.Bands.ToArray()
                Me.counts.Add(name, 0)
            Next
            For i As Integer = 0 To visible.RowCount - 1
                Dim key = visible.Row(i).Text("authority_code")
                Me.shown.Add(key, True)
                Dim name = Category(report.Geography.RowByKey(key))
                Me.counts[name] = Me.counts[name] + 1
            Next
        End Sub

        ' Both hosts use a 400 by 300 EPSG:4326 viewport fitted to [0,0,8,6].
        ' The 10% margins leave 40 logical pixels per degree. Resolve hits
        ' with exact predicates on the source rings, including detached parts.
        Public Function Hit(x As Integer, y As Integer) As String
            Dim key = Me.report.Areas.UniqueInterior(ToDecimal(x - 40) / 40D, ToDecimal(270 - y) / 40D)
            If Me.shown.ContainsKey(key) Then
                Return key
            End If
            Return ""
        End Function

        Private Function Fill(item As Data.Row) As String
            If Not Me.shown.ContainsKey(item.Text("authority_code")) Then
                Return "#EDF0EC"
            End If
            Return Me.palette.Colours[Category(item)]
        End Function

        ' Each fixture supplies one label point in the source CRS. It is only
        ' an annotation. The polygon predicates decide which area was clicked.
        Private Function LabelPoint(key As String) As JsonValue
            Dim props = JsonGet(Me.report.Areas.Source(key), "properties")
            For Each name In JsonKeys(props)
                If name = "label_point" Then
                    Return JsonGet(props, name)
                End If
            Next
            Return JsonNull()
        End Function

        Private Function Ink(item As Data.Row) As String
            If Not Me.shown.ContainsKey(item.Text("authority_code")) Then
                Return "#637775"
            ElseIf Category(item) = "at least 1000 GBP" Then
                Return "#FFFFFF"
            End If
            Return "#143637"
        End Function

        Public Sub Paint(view As MapView, layer As MapLayer, selected As String)
            For i As Integer = 0 To Me.report.ByFeature.RowCount - 1
                Dim item = Me.report.ByFeature.Row(i)
                Dim width = 1
                If item.Text("authority_code") = selected Then
                    width = 5
                End If
                layer.SetFeatureStyle(item.IntegerValue("FeatureIndex"), Me.Fill(item), "#12343D", width, 3)
            Next
            view.Render()
            For i As Integer = 0 To Me.report.ByFeature.RowCount - 1
                Dim item = Me.report.ByFeature.Row(i)
                Dim key = item.Text("authority_code")
                Dim point = Me.LabelPoint(key)
                If JsonKind(point) = "Array" Then
                    Dim xy = view.CoordinateToScreen(JsonDbl(JsonAt(point, 0)), JsonDbl(JsonAt(point, 1)))
                    view.Canvas.DrawText(key, xy[0] - 22, xy[1] + 5, 13, Me.Ink(item))
                End If
            Next
        End Sub

        Public Sub PaintLegend(canvas As UICanvas)
            canvas.Clear("#FFFFFF")
            Dim y = 6
            For Each name In Me.palette.Bands.ToArray()
                Dim count = Me.counts[name]
                If count > 0 Then
                    canvas.DrawRectangle(8, y, 17, 17, Me.palette.Colours[name], True)
                    canvas.DrawRectangle(8, y, 17, 17, "#234252")
                    canvas.DrawText(Title(name) & " (" & ToStr(count) & ")", 36, y + 14, 14, "#183438")
                    y += 24
                End If
            Next
        End Sub

        Public Function ExportTable(basis As String) As CsvTable
            Dim csv = CsvAppendRow(CsvCreate(8), Split("authority_code,basis,amount_pence,coverage_status,rejection_count,legend,fill,location", ","))
            For i As Integer = 0 To Me.report.ByFeature.RowCount - 1
                Dim item = Me.report.ByFeature.Row(i)
                Dim fields = New String[8]
                fields[0] = item.Text("authority_code")
                fields[1] = basis
                fields[2] = Money(item)
                fields[3] = ""
                fields[4] = ""
                If item.BooleanValue("Matched") Then
                    fields[3] = item.Text("coverage_status")
                    fields[4] = ToStr(item.IntegerValue("rejection_count"))
                End If
                fields[5] = Category(item)
                fields[6] = Me.palette.Colours[fields[5]]
                fields[7] = "mapped"
                csv = CsvAppendRow(csv, fields)
            Next
            For i As Integer = 0 To Me.report.ByPayment.RowCount - 1
                Dim item = Me.report.ByPayment.Row(i)
                If Not item.BooleanValue("Matched") Then
                    Dim fields = New String[8]
                    fields[0] = item.Text("authority_code")
                    fields[1] = basis
                    fields[2] = ToStr(item.IntegerValue("amount_pence"))
                    fields[3] = item.Text("coverage_status")
                    fields[4] = ToStr(item.IntegerValue("rejection_count"))
                    fields[5] = ""
                    fields[6] = ""
                    fields[7] = "unmatched"
                    csv = CsvAppendRow(csv, fields)
                End If
            Next
            Return csv
        End Function

        Public Function Presentation(selected As String, basis As String) As JsonValue
            Dim shapes = JsonArray()
            For i As Integer = 0 To Me.report.ByFeature.RowCount - 1
                Dim item = Me.report.ByFeature.Row(i)
                Dim key = item.Text("authority_code")
                Dim shape = JsonSet(JsonObject(), "geometry", JsonGet(Me.report.Areas.Source(key), "geometry"))
                shape = JsonSet(shape, "code", JsonFromString(key))
                shape = JsonSet(shape, "fill", JsonFromString(Me.Fill(item)))
                shape = JsonSet(shape, "label", Me.LabelPoint(key))
                shape = JsonSet(shape, "ink", JsonFromString(Me.Ink(item)))
                shape = JsonSet(shape, "selected", JsonFromBool(key = selected))
                shape = JsonSet(shape, "visible", JsonFromBool(Me.shown.ContainsKey(key)))
                shape = JsonSet(shape, "band", JsonFromString(Title(Category(item))))
                shapes = JsonAppend(shapes, shape)
            Next
            Dim legend = JsonArray()
            For Each name In Me.palette.Bands.ToArray()
                If Me.counts[name] > 0 Then
                    Dim entry = JsonSet(JsonObject(), "label", JsonFromString(Title(name)))
                    entry = JsonSet(entry, "fill", JsonFromString(Me.palette.Colours[name]))
                    entry = JsonSet(entry, "count", JsonFromInt(Me.counts[name]))
                    legend = JsonAppend(legend, entry)
                End If
            Next
            Dim layer = JsonSet(JsonObject(), "features", shapes)
            layer = JsonSet(layer, "legend", legend)
            layer = JsonSet(layer, "basis", JsonFromString(basis))
            Return JsonSet(layer, "csv", JsonFromString(CsvText(Me.ExportTable(basis))))
        End Function
    End Class
End Module
