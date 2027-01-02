' G1. Offline join for one period, basis and boundary vintage.
Import Data
Import Map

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

Function RequireIntegers(source As Data.Table, name As String) As Data.Table
    Dim result = source.ConvertColumn(name, Data.ColumnKind.Integer)
    If result.Rejected.RowCount <> 0 Then
        Dim issue = result.Diagnostics[0]
        Throw $"{name} on line {issue.FirstLine} has error {issue.Code}"
    End If
    Return result.Accepted
End Function

Dim args = Arguments()
If args.Length <> 2 Then
    Throw "Use join.bas summary.csv accepted|adjusted"
End If
Dim basis = args[1]
If basis <> "accepted" And basis <> "adjusted" Then
    Throw "Unknown basis"
End If
Dim raw = Data.ReadCsv(args[0])
If raw.RowCount = 0 Or raw.Headings.Length <> 8 Or Join(raw.Headings, ",") <> "authority_code,boundary_vintage,period_start,period_end,basis,amount_pence,coverage_status,rejection_count" Then
    Throw "Wrong summary schema or no rows"
End If
Dim source = RequireIntegers(RequireIntegers(raw, "amount_pence"), "rejection_count")
Dim inputTotal As Decimal
For r As Integer = 0 To source.RowCount - 1
    Dim row = source.Row(r)
    If row.Text("boundary_vintage") <> "2025-04-01" Or row.Text("period_start") <> "2025-12-01" Or row.Text("period_end") <> "2025-12-31" Or row.Text("basis") <> basis Then
        Throw "Mixed vintage, period or basis"
    End If
    If Trim(row.Text("authority_code")) = "" Then
        Throw "Missing summary code"
    End If
    Dim count = row.IntegerValue("rejection_count")
    Dim status = row.Text("coverage_status")
    If status <> "complete" And status <> "incomplete" Then
        Throw "Unrecognised coverage"
    End If
    If count < 0 Or (count > 0 And status <> "incomplete") Then
        Throw "Conflicting rejection count"
    End If
    inputTotal += row.IntegerValue("amount_pence")
Next

Dim colours = New Dictionary(Of String, String)()
colours.Add("incomplete", "#F2AD45")
colours.Add("no observation", "#CED5DB")
colours.Add("zero", "#FFFFFF")
colours.Add("net credit", "#B69BD9")
colours.Add("below 1000 GBP", "#7DC8B2")
colours.Add("at least 1000 GBP", "#146C66")
Dim view = Map.Create(800, 480)
Dim areas = view.LoadGeoJson("Synthetic authorities", "areas.geojson")
Dim features = JsonGet(areas.GeoJson, "features")
Dim codes = CsvAppendRow(CsvCreate(1), Split("authority_code", ","))
For i As Integer = 0 To areas.FeatureCount - 1
    Dim props = JsonGet(JsonAt(features, i), "properties")
    Dim field = New String[1]
    field[0] = JsonString(JsonGet(props, "authority_code"))
    If JsonString(JsonGet(props, "boundary_vintage")) <> "2025-04-01" Or Trim(field[0]) = "" Then
        Throw "Invalid area code or vintage"
    End If
    codes = CsvAppendRow(codes, field)
Next

' Both sides require unique codes. Keep feature order for styling and publication
' order for unmatched records. Each Lookup checks the right-hand side for duplicates.
Dim boundaries = Data.FromCsv(codes)
Dim byFeature = boundaries.Lookup(source, "authority_code", "authority_code")
Dim byPayment = source.Lookup(boundaries, "authority_code", "authority_code")
Dim report = CsvAppendRow(CsvCreate(4), Split("authority_code,amount_pence,legend,fill", ","))
Dim mapped As Decimal
For i As Integer = 0 To byFeature.RowCount - 1
    Dim area = byFeature.Row(i)
    Dim category = "no observation"
    Dim money = ""
    If area.BooleanValue("Matched") Then
        Dim amount = area.IntegerValue("amount_pence")
        money = ToStr(amount)
        category = Band(area.Text("coverage_status"), amount)
        mapped += amount
    ElseIf Not area.IsMissing("amount_pence") Then
        Throw "Unmatched area acquired an amount"
    End If
    areas.SetFeatureStyle(i, colours[category], "#234252", 2, 3)
    Dim fields As String[] = New String[4]
    fields[0] = area.Text("authority_code")
    fields[1] = money
    fields[2] = category
    fields[3] = colours[category]
    report = CsvAppendRow(report, fields)
    Print Join(fields, " | ")
Next
Dim unmatched As Decimal
For r As Integer = 0 To byPayment.RowCount - 1
    Dim payment = byPayment.Row(r)
    If Not payment.BooleanValue("Matched") Then
        Dim rest = payment.IntegerValue("amount_pence")
        unmatched += rest
        Print $"Unmatched {payment.Text("authority_code")} {rest}p"
    End If
Next
If mapped + unmatched <> inputTotal Then
    Throw "Reconciliation failed"
End If
Print $"Mapped {mapped}p, unmatched {unmatched}p, input {inputTotal}p"
view.FitLayers()
view.Render()
CreateDirectory("output")
Dim stem = "output/" & basis
view.Canvas.Save(stem & ".png")
view.SaveLeaflet(stem & ".html")
WriteCsv(stem & ".csv", report)
