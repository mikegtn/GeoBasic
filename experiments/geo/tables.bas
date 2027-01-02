' Directly bind the typed geographical table and all spatial candidates.
Import Data
Import "GeoTable.bas"
Import "AreaReports.bas"

Sub Require(ok As Boolean, reason As String)
    If Not ok Then
        Throw reason
    End If
End Sub

Function PointInputs() As Data.Table
    Dim cr = CharFromCode(10)
    Dim raw = "Reference,X,Y,Pence" & cr & "island,6.5,5.5,100" & cr & "border,4,2,200" & cr & "hole,1.5,1.5,300" & cr & "vertex,4,4,400" & cr & "edge,1,1.5,500"
    Dim rows = Data.FromCsv(ParseCsv(raw))
    rows = rows.ConvertColumn("X", Data.ColumnKind.Decimal).Accepted
    rows = rows.ConvertColumn("Y", Data.ColumnKind.Decimal).Accepted
    Return rows.ConvertColumn("Pence", Data.ColumnKind.Integer).Accepted
End Function

Sub Reject(layer As GeoTable.Layer, rows As Data.Table, operation As String, expected As String)
    Try
        If operation = "lookup" Then
            Dim table = layer.Lookup(rows, "code")
        ElseIf operation = "point" Then
            Dim result = GeoTable.Associate(layer, rows, "Reference", "X", "Y")
        ElseIf operation = "source" Then
            Dim source = layer.Source("absent")
        Else
            Dim hit = layer.Candidates(" ", 3D, 3D)
        End If
    Catch err As Exception
        If InStr(err.Message, expected) = 0 Then
            Throw err.Message
        End If
        Return
    End Try
    Throw "Expected " & expected
End Sub

Sub CheckLineage(features As JsonValue)
    Dim cr = CharFromCode(10)
    Dim left = JsonSet(JsonAt(features, 0), "properties", ParseJson("{""key"":""001""}"))
    Dim right = JsonSet(JsonAt(features, 1), "properties", ParseJson("{""key"":""1""}"))
    Dim pair = JsonAppend(JsonAppend(JsonArray(), left), right)
    Dim layer = GeoTable.Prepare(pair, "key")
    Dim values = Data.FromCsv(ParseCsv("code,Amount,Verified" & cr & "1,23.20,True" & cr & "001,0.10,False" & cr & "outside,5.00,False"))
    values = values.ConvertColumn("Amount", Data.ColumnKind.Decimal).Accepted
    values = values.ConvertColumn("Verified", Data.ColumnKind.Boolean).Accepted
    Dim joined = layer.Lookup(values, "code")
    Dim record = joined.RowByKey("001")
    Require(record.DecimalValue("Amount") = 0.10D And Not record.BooleanValue("Verified"), "Typed attributes lost")
    Require(record.Raw("Amount").Raw = "0.10" And record.Raw("Amount").Record = 2, "Lost original token")
    Require(joined.RowByKey("1").IntegerValue("FeatureIndex") = 1 And JsonText(layer.Source("001")) = JsonText(left), "Distinct string keys merged")
    Require(Not joined.ByAttribute.Row(2).BooleanValue("Matched") And joined.ByAttribute.Row(2).IsMissing("FeatureIndex"), "Unknown code dropped")
    Dim bad = Data.FromCsv(ParseCsv("code,name" & cr & "A,B" & cr & "B,C" & cr & "A,A"))
    Reject(layer, bad.SortBy("name", False), "lookup", "duplicated at records 3 and 1")
    Dim blank = Data.FromCsv(ParseCsv("code,name" & cr & "Z,B" & cr & " ,A"))
    Reject(layer, blank.SortBy("name", False), "lookup", "Missing key 'code' at record 2")
    Reject(layer, Data.FromCsv(ParseCsv("code" & cr & "1")).ConvertColumn("code", Data.ColumnKind.Integer).Accepted, "lookup", "Expected text key 'code' at record 1")
    Reject(layer, values, "source", "Unknown feature key 'absent'")
    Reject(layer, values, "blank", "Missing point reference")
    Dim offGrid = Data.FromCsv(ParseCsv("Reference,X,Y" & cr & "valid,1,2" & cr & "invalid,0.0000000001,1"))
    offGrid = offGrid.ConvertColumn("X", Data.ColumnKind.Decimal).Accepted
    offGrid = offGrid.ConvertColumn("Y", Data.ColumnKind.Decimal).Accepted
    Reject(layer, offGrid.SortBy("X", False), "point", "Point 'invalid' at record 2")
    Dim repeated = Data.FromCsv(ParseCsv("Reference,X,Y" & cr & "same,1,2" & cr & "same,2,3"))
    Reject(layer, repeated, "point", "duplicated at records 1 and 2")
    Dim noResults = GeoTable.Associate(layer, PointInputs().Preview(5, 1), "Reference", "X", "Y")
    Require(noResults.ByPoint.RowCount = 0 And noResults.Candidates.RowCount = 0, "Empty points changed")
    Dim empty = GeoTable.Prepare(JsonArray(), "key")
    Dim none = GeoTable.Associate(empty, PointInputs(), "Reference", "X", "Y")
    Require(none.ByPoint.RowCount = 5 And none.Candidates.RowCount = 0 And none.ByPoint.Row(0).Text("PointStatus") = "unmatched", "Empty layer lost points")
End Sub

Dim features = JsonGet(ParseJson(ReadText("areas.geojson")), "features")
Dim layer = AreaReports.Prepare(features)
Dim points = PointInputs().SortBy("Pence", True)
Dim result = GeoTable.Associate(layer, points, "Reference", "X", "Y")
Dim view = result.ByPoint
Dim hits = result.Candidates
Require(view.RowCount = 5 And hits.RowCount = 7, "Keep the two row counts distinct")
Dim statuses = Split("boundary,multiple,unmatched,multiple,inside", ",")
Dim counts = Split("1,3,0,2,1", ",")
Dim total As Integer
For i As Integer = 0 To view.RowCount - 1
    Dim item = view.Row(i)
    Require(item.Text("PointStatus") = statuses[i] And item.IntegerValue("CandidateCount") = ToInt(counts[i]), "Wrong spatial result")
    Require(item.Raw("Reference").Record = 5 - i, "Reorder lost source record")
    total += item.IntegerValue("Pence")
Next
Require(total = 1500 And view.Row(4).DecimalValue("X") = 6.5D, "Typed inputs must survive a one-to-many match")
Dim keys = Split("TEST-A,TEST-A,TEST-B,TEST-C,TEST-A,TEST-B,TEST-B", ",")
Dim records = Split("5,4,4,4,2,2,1", ",")
For i As Integer = 0 To hits.RowCount - 1
    Dim link = hits.Row(i)
    Dim original = link.IntegerValue("SourceRecord")
    Require(original = ToInt(records[i]) And link.Text("SourceRef") = view.Row(5 - original).Text("Reference"), "Candidate lost source identity")
    Require(link.Text("FeatureKey") = keys[i] And link.IntegerValue("FeatureIndex") = layer.IndexOf(keys[i]), "Wrong source feature")
    If i = 6 Then
        Require(link.Text("Relation") = "inside", "Wrong island relation")
    Else
        Require(link.Text("Relation") = "boundary", "Wrong boundary relation")
    End If
Next
Require(layer.UniqueInterior(6.5D, 5.5D) = "TEST-B", "Find island")
Require(layer.UniqueInterior(4D, 2D) = "" And layer.UniqueInterior(1D, 1.5D) = "" And layer.UniqueInterior(1.5D, 1.5D) = "", "Ambiguity allocated silently")
Dim overlap = JsonSet(JsonAt(features, 0), "properties", ParseJson("{""authority_code"":""TEST-D""}"))
Dim both = GeoTable.Prepare(JsonAppend(features, overlap), "authority_code")
Dim ambiguous = both.Candidates("overlap", 3D, 3D)
Require(ambiguous.Status = "multiple" And ambiguous.SourceRef = "overlap" And ambiguous.Matches.Length = 2, "Overlapping interiors")
Require(ambiguous.Matches[0].Key = "TEST-A" And ambiguous.Matches[1].Key = "TEST-D" And both.UniqueInterior(3D, 3D) = "", "Overlap order or allocation")
Print "PASS 5 point rows, 7 candidates, 1500p once, no implicit allocation"

Dim report = AreaReports.AttachLayer(layer, Data.ReadCsv("accepted.csv"), "accepted")
Dim adjusted = AreaReports.AttachLayer(layer, Data.ReadCsv("adjusted.csv"), "adjusted")
Dim window = New UIWindow("Spatial rows", "Headless")
window.LoadXml("<DataGrid Name=""grid""/>")
Dim grid = window.Find("grid")
Data.BindTable(grid, report.Geography)
window.Show()
Dim typed = report.Geography.RowByKey("TEST-B")
Require(typed.IntegerValue("FeatureIndex") = 1 And typed.IntegerValue("amount_pence") = 145000, "Typed lookup")
Require(typed.Raw("amount_pence").Record = 2 And typed.Raw("amount_pence").FirstLine = 3, "Payment lineage")
Require(Not report.Geography.RowByKey("TEST-C").BooleanValue("Matched") And report.Geography.RowByKey("TEST-C").IsMissing("amount_pence"), "No observation")
Require(CsvCell(grid.Data, 1, 0) = "TEST-B" And Not grid.Editable, "Bind geographical table")
Data.BindTable(grid, adjusted.Geography)
window.Refresh()
Require(adjusted.Geography.RowByKey("TEST-B").IntegerValue("amount_pence") = 85000 And report.Geography.RowByKey("TEST-B").IntegerValue("amount_pence") = 145000, "Independent attributes")
Data.BindTable(grid, hits)
window.Refresh()
Require(CsvRows(grid.Data) = 7 And CsvCell(grid.Data, 5, 2) = "TEST-B", "Bind candidate detail")
window.Close()
Print "PASS typed feature identity, lineage and direct binding"
CheckLineage(features)
Print "PASS source keys, diagnostic records, empty layers and invalid inputs"
