' Supply a new .xlsx or .ods file path on standard input.
Dim workbook = New Database("Spreadsheet", ReadLine())
workbook.Open()
Try
    Transaction
        workbook.CreateWorksheet("Calculations", Split("Input,Double,Triple", ","))

        Dim rows = New List(Of Dictionary(Of String,DBValue))()
        For rowNumber As Integer = 2 To 4
            Dim row = New Dictionary(Of String,DBValue)()
            row.Add("_Row", New DBValue(rowNumber))
            row.Add("Input", New DBValue(rowNumber * 10))
            rows.Add(row)
        Next
        workbook.InsertMany("Calculations", rows)
        workbook.SetSharedFormula("Calculations", "B2:B4", "=A2*2")
        workbook.SetArrayFormula("Calculations", "C2:C4", "=A2:A4*3")

        Dim heading = New Dictionary(Of String,String)()
        heading.Add("Bold", "true")
        heading.Add("FontColor", "#17324D")
        heading.Add("FillColor", "#DAE8F2")
        workbook.FormatRange("Calculations", "A1:C1", heading)
        Dim numeric = New Dictionary(Of String,String)()
        numeric.Add("NumberFormat", "integer")
        workbook.FormatRange("Calculations", "A2:C4", numeric)
    End Transaction

    Dim results = workbook.Select(Of List(Of Dictionary(Of String,DBValue)))(New DBQuery("Calculations").OrderBy("_Row"))
    For Each row In results
        Print ToStr(row["Input"].ToInt()) & " " & ToStr(row["Double"].ToInt()) & " " & ToStr(row["Triple"].ToInt())
    Next
Finally
    workbook.Close()
End Try
