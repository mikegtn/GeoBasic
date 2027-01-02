' Exercise the public Data module without a UI backend or user module store.
Import Data

Sub CheckSmall(source As Data.Table)
    Dim result = source.ConvertColumn("Amount", Data.ColumnKind.Decimal)
    Dim amounts = result.Accepted.DecimalValues("Amount")
    If amounts.Length <> 2 Or amounts.Sum() <> 0.30D Or result.Accepted.Sum("Amount") <> 0.30D Then
        Throw "Wrong Decimal subtotal"
    End If
    If result.RejectedRow(0).Text("Key") <> "002" Or result.RejectedRow(0).Raw("Amount").Raw <> "TBC" Then
        Throw "Lost original rejected row"
    End If
    Dim headings = source.Headings
    headings[0] = "changed"
    Dim issues = result.Diagnostics
    issues[0].Code = "changed"
    If source.Headings[0] <> "Key" Or result.Diagnostics[0].Code <> "invalid_decimal" Then
        Throw "A caller changed the source or diagnostics"
    End If
    Print Join(CsvRow(result.DiagnosticsTable.Cells, 0), ",")
End Sub

Sub CheckTokens(path As String, epoch As Boolean)
    Dim source = Data.ReadExcel(path, "Tokens", 2)
    Dim first = source.Row(0)
    If first.Text(source.Headings[0]) <> "001" Or first.Raw("Value").Date1904 <> epoch Then
        Throw "Text or date system changed"
    End If
    Dim result = source.ConvertColumn("Value", Data.ColumnKind.Decimal)
    If result.Accepted.Row(0).DecimalValue("Value") * 100 <> 9007199254740993D Then
        Throw "Lost precision above 2^53"
    End If
    Dim scaled = result.Accepted.Row(1)
    If scaled.Raw("Value").Raw <> "1234E-2" Or scaled.DecimalValue("Value") <> 12.34D Then
        Throw "Lost exponent token"
    End If
    Dim details = result.Diagnostics
    If details.Length <> 5 Or details[0].Code <> "missing" Or details[1].Code <> "cell_error" Or details[2].Code <> "formula" Or details[3].Code <> "precision" Or details[4].Code <> "overflow" Then
        Throw "Unexpected XLSX diagnostics"
    End If
    If Not result.RejectedRow(0).IsMissing("Value") Or details[2].Cell <> "B7" Or details[2].Raw <> "5+5" Then
        Throw "Missing position or cached formula handling"
    End If
    Dim dates = source.Preview(7, 2).ConvertColumn("Value", Data.ColumnKind.DateTime)
    If epoch Then
        If dates.Accepted.Row(0).DateValue("Value") <> ParseDateTime("1904-03-02") Or dates.Accepted.Row(1).DateValue("Value") <> ParseDateTime("1904-03-01") Then
            Throw "Wrong 1904 epoch"
        End If
    Else
        If dates.Accepted.Row(0).DateValue("Value") <> ParseDateTime("1900-03-01") Or dates.Diagnostics[0].Cell <> "B11" Then
            Throw "Wrong 1900 leap day"
        End If
    End If
End Sub

CheckSmall(Data.ReadCsv("small.csv"))
CheckSmall(Data.ReadExcel("tokens-1900.xlsx", "Small", 1))
CheckTokens("tokens-1900.xlsx", False)
CheckTokens("tokens-1904.xlsx", True)

Dim mixed = Data.ReadCsv("mixed.csv")
Dim parsed = mixed.ConvertColumn("Amount", Data.ColumnKind.Decimal)
If parsed.Accepted.Sum("Amount") <> -2.495D Or parsed.Diagnostics[0].Code <> "empty" Or parsed.Diagnostics[1].Code <> "invalid_decimal" Then
    Throw "Wrong mixed subtotal or diagnostics"
End If
Dim multiline = mixed.Row(1).Raw("Note")
If multiline.FirstLine <> 3 Or multiline.LastLine <> 4 Or mixed.Row(2).Raw("Note").FirstLine <> 5 Then
    Throw "Incorrect physical line counts"
End If
Dim typed = Data.ReadCsv("types.csv")
Dim integers = typed.ConvertColumn("N", Data.ColumnKind.Integer)
If integers.Accepted.Row(0).IntegerValue("N") <> -3 Or integers.Diagnostics[0].Code <> "overflow" Or integers.Diagnostics[1].Code <> "invalid_integer" Then
    Throw "Integer parsing or range"
End If
Dim flags = typed.ConvertColumn("Flag", Data.ColumnKind.Boolean)
If Not flags.Accepted.Row(0).BooleanValue("Flag") Or flags.Accepted.Row(1).BooleanValue("Flag") Or flags.Diagnostics[0].Code <> "invalid_boolean" Then
    Throw "Boolean parsing"
End If
Dim dates = flags.Accepted.ConvertColumn("When", Data.ColumnKind.DateTime)
If dates.Accepted.Row(0).DateValue("When") <> ParseDateTime("2026-01-01") Or dates.Diagnostics[0].Code <> "invalid_date" Then
    Throw "Date parsing"
End If
Dim text = typed.ConvertColumn("Note", Data.ColumnKind.String)
If text.Accepted.Row(0).Text("Note") <> "" Or text.Accepted.Row(0).IsMissing("Note") Then
    Throw "Present empty string became missing"
End If
Dim grouped = typed.ConvertColumn("Amount", Data.ColumnKind.Decimal).Accepted.GroupBy("Code").Sum("Amount")
If grouped.RowCount <> 2 Or grouped.Row(0).Text("Code") <> "b" Or grouped.Row(0).DecimalValue("Amount") <> 0.4D Or grouped.Row(1).Text("Code") <> "B" Then
    Throw "Ordinal grouping or encounter order"
End If
Print "PASS typed snapshots"
