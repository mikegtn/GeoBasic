' G1. Offline join for one period, basis and boundary vintage.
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

Dim args = Arguments()
If args.Length <> 2 Then
    Throw "Use join.bas summary.csv accepted|adjusted"
End If
Dim basis = args[1]
If basis <> "accepted" And basis <> "adjusted" Then
    Throw "Unknown basis"
End If
Dim source = ReadCsv(args[0])
If CsvRows(source) < 2 Or Join(CsvRow(source, 0), ",") <> "authority_code,boundary_vintage,period_start,period_end,basis,amount_pence,coverage_status,rejection_count" Then
    Throw "Wrong summary schema or no rows"
End If
Dim records = New Dictionary(Of String, Integer)()
Dim inputTotal As Integer = 0
For r As Integer = 1 To CsvRows(source) - 1
    Dim row = CsvRow(source, r)
    If row[1] <> "2025-04-01" Or row[2] <> "2025-12-01" Or row[3] <> "2025-12-31" Or row[4] <> basis Then
        Throw "Mixed vintage, period or basis"
    End If
    If Trim(row[0]) = "" Or records.ContainsKey(row[0]) Then
        Throw "Missing or duplicate summary code"
    End If
    If ToInt(row[7]) < 0 Or (ToInt(row[7]) > 0 And row[6] <> "incomplete") Then
        Throw "Conflicting rejection count"
    End If
    Dim amount = ToInt(row[5])
    Dim label = Band(row[6], amount)
    records.Add(row[0], r)
    inputTotal += amount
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
Dim seen = New Dictionary(Of String, Boolean)()
Dim report = CsvAppendRow(CsvCreate(4), Split("authority_code,amount_pence,legend,fill", ","))
Dim mapped As Integer = 0
For i As Integer = 0 To areas.FeatureCount - 1
    Dim props = JsonGet(JsonAt(features, i), "properties")
    Dim code = JsonString(JsonGet(props, "authority_code"))
    If JsonString(JsonGet(props, "boundary_vintage")) <> "2025-04-01" Or Trim(code) = "" Or seen.ContainsKey(code) Then
        Throw "Invalid area code or vintage"
    End If
    seen.Add(code, True)
    Dim category = "no observation"
    Dim money = ""
    If records.ContainsKey(code) Then
        Dim recordIndex = records[code]
        money = CsvCell(source, recordIndex, 5)
        category = Band(CsvCell(source, recordIndex, 6), ToInt(money))
        mapped += ToInt(money)
    End If
    areas.SetFeatureStyle(i, colours[category], "#234252", 2, 3)
    Dim fields As String[] = New String[4]
    fields[0] = code
    fields[1] = money
    fields[2] = category
    fields[3] = colours[category]
    report = CsvAppendRow(report, fields)
    Print Join(fields, " | ")
Next
Dim unmatched As Integer = 0
For r As Integer = 1 To CsvRows(source) - 1
    Dim key = CsvCell(source, r, 0)
    If Not seen.ContainsKey(key) Then
        Dim rest = ToInt(CsvCell(source, r, 5))
        unmatched += rest
        Print $"Unmatched {key} {rest}p"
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
