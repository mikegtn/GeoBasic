' G1. Offline join for one period, basis and boundary vintage.
Import Data
Import Map
Import "AreaReports.bas"
Import "Thematic.bas"

Dim args = Arguments()
If args.Length <> 2 Then
    Throw "Use join.bas summary.csv accepted|adjusted"
End If
Dim basis = args[1]
Dim raw = Data.ReadCsv(args[0])

Dim palette = New Thematic.Palette()
' Validate original numeric tokens before the renderer projects or converts them.
Dim collection = ParseJson(ReadText("areas.geojson"))
Dim totals = AreaReports.Attach(JsonGet(collection, "features"), raw, basis)
Dim view = Map.Create(800, 480)
Dim areas = view.AddGeoJson("Synthetic authorities", collection)
Dim byFeature = totals.ByFeature
Dim byPayment = totals.ByPayment
Dim report = CsvAppendRow(CsvCreate(4), Split("authority_code,amount_pence,legend,fill", ","))
For i As Integer = 0 To byFeature.RowCount - 1
    Dim area = byFeature.Row(i)
    Dim category = Thematic.Category(area)
    Dim money = Thematic.Money(area)
    areas.SetFeatureStyle(area.IntegerValue("FeatureIndex"), palette.Colours[category], "#234252", 2, 3)
    Dim fields As String[] = New String[4]
    fields[0] = area.Text("authority_code")
    fields[1] = money
    fields[2] = category
    fields[3] = palette.Colours[category]
    report = CsvAppendRow(report, fields)
    Print Join(fields, " | ")
Next
For r As Integer = 0 To byPayment.RowCount - 1
    Dim payment = byPayment.Row(r)
    If Not payment.BooleanValue("Matched") Then
        Dim rest = payment.IntegerValue("amount_pence")
        Print $"Unmatched {payment.Text("authority_code")} {rest}p"
    End If
Next
Print $"Mapped {totals.Mapped}p, unmatched {totals.Unmatched}p, input {totals.InputTotal}p"
view.FitLayers()
view.Render()
CreateDirectory("output")
Dim stem = "output/" & basis
view.Canvas.Save(stem & ".png")
view.SaveLeaflet(stem & ".html")
WriteCsv(stem & ".csv", report)
