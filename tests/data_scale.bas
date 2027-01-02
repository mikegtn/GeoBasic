' Aggregate in input order and retain only one batch and one entry per key.
Import Data

Dim args = Arguments()
Dim size = ToInt(args[1])
Dim expected = ToInt(args[2])
Dim keys = New List(Of String)()
Dim counts = New Dictionary(Of String, Integer)()
Dim totals = New Dictionary(Of String, Decimal)()
Dim grand As Decimal
Dim seen = 0
Dim reader = Data.OpenCsv(args[0], size)
Try
    Dim part = reader.ReadBatch()
    While part <> Nothing
        If part.Headings.Length <> 8 Or part.RowCount > size Or part.RowCount = 0 Then
            Throw "Wrong batch shape"
        End If
        Dim result = part.ConvertColumn("Amount", Data.ColumnKind.Decimal)
        If result.Rejected.RowCount <> 0 Then
            Throw "Unexpected rejected record"
        End If
        Dim rows = result.Accepted
        If rows.Row(0).Raw("Key").Record <> seen + 1 Then
            Throw "Batch lost its starting record"
        End If
        For i As Integer = 0 To rows.RowCount - 1
            Dim item = rows.Row(i)
            Dim code = item.Text("Key")
            Dim amount = item.DecimalValue("Amount")
            If Not counts.ContainsKey(code) Then
                keys.Add(code)
                counts.Add(code, 0)
                totals.Add(code, 0D)
            End If
            counts[code] = counts[code] + 1
            totals[code] = totals[code] + amount
            grand += amount
            seen += 1
        Next
        part = reader.ReadBatch()
    End While
Finally
    reader.Close()
End Try
If seen <> expected Or keys.Count <> 100 Or grand <> expected * 0.01D Then
    Throw "Wrong number of rows, keys or grand total"
End If
For i As Integer = 0 To keys.Count - 1
    Dim code = keys[i]
    If code <> FormatNumber(i, "000") Or counts[code] * 100 <> expected Or totals[code] * 100 <> grand Then
        Throw "Wrong order, count or key total"
    End If
Next
Print $"{seen} rows, {keys.Count} keys, {FormatNumber(grand, "0.00")} total"
