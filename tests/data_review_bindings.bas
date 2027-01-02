' Run from the repository root with the packaged Data module.
Import Data

Class Candidate Implements Data.ITableView
    Public Property Headings As String[]
    Public Property Cells As CsvTable

    Public Sub New(names As String, cells As CsvTable)
        Me.Headings = Split(names, "|")
        Me.Cells = cells
    End Sub
End Class

Sub ExpectOriginal(grid As UIElement)
    If Join(grid.Columns, "|") <> "Key|Amount" Or CsvRows(grid.Data) <> 2 Or CsvColumns(grid.Data) <> 2 Then
        Throw "The previous schema or row count changed"
    End If
    If grid.SelectedIndex <> 1 Or grid.SelectedText <> "001" Or CsvCell(grid.Data, 1, 1) <> "0.20" Or grid.Editable Then
        Throw "Lost the selected payment or its read-only state"
    End If
End Sub

Sub ExpectFailure(window As UIWindow, grid As UIElement, view As Data.ITableView)
    Dim failed = False
    Try
        Data.BindTable(grid, view)
    Catch err As Exception
        failed = True
    End Try
    If Not failed Then
        Throw "Accepted an invalid replacement"
    End If
    ExpectOriginal(grid)
    window.Refresh()
    ExpectOriginal(grid)
End Sub

Sub CheckReadOnly(grid As UIElement)
    Dim refused = 0
    Try
        grid.Data = CsvCreate(2)
    Catch err As Exception
        refused += 1
    End Try
    Try
        grid.Columns = Split("Code|Price", "|")
    Catch err As Exception
        refused += 1
    End Try
    If refused <> 2 Then
        Throw "A bound table allowed independent changes to its cells or headings"
    End If
    ExpectOriginal(grid)
End Sub

Sub CheckEditableConflict(grid As UIElement, accepted As Data.Table)
    Dim db = New Database("SQLite", "Data Source=:memory:")
    db.Open()
    Try
        Dim schema = New DBTable("notes").Column("id", "Integer").Column("note", "String", False, 40).PrimaryKey("id")
        db.CreateTable(schema)
        db.ExecuteSql("INSERT INTO notes (id, note) VALUES (1, 'saved')")
        Dim query = New DBQuery("notes").ProjectAs("id", "Id").ProjectAs("note", "Note")
        Dim failed = False
        Try
            grid.BindEditableQuery(db, query, schema, Split("Note", "|"))
        Catch err As Exception
            failed = True
        End Try
        If Not failed Then
            Throw "Editable query replaced a bound table"
        End If
        ExpectOriginal(grid)
        If Not grid.Unbind("Data") Or grid.Unbind("Columns") Then
            Throw "Unbinding Data must detach both properties"
        End If
        ExpectOriginal(grid)
        grid.BindEditableQuery(db, query, schema, Split("Note", "|"))
        grid.SelectedIndex = 0
        failed = False
        Try
            Data.BindTable(grid, accepted)
        Catch err As Exception
            failed = True
        End Try
        If Not failed Or Not grid.Editable Or grid.SelectedIndex <> 0 Or CsvCell(grid.Data, 0, 1) <> "saved" Then
            Throw "Table replacement damaged the editable binding"
        End If
        grid.Unbind("Data")
    Finally
        db.Close()
    End Try
End Sub

Dim window = New UIWindow("Snapshot checks", "Headless")
window.LoadXml("<StackPanel><DataGrid Name=""grid""/></StackPanel>")
Dim grid = window.Find("grid")
Dim temporary = CreateTempFile()
Dim result As Data.Conversion
Try
    WriteText(temporary, ReadText("tests/fixtures/m0-data/small.csv"))
    result = Data.ReadCsv(temporary).ConvertColumn("Amount", Data.ColumnKind.Decimal)
Finally
    DeleteFile(temporary)
End Try

Try
    Data.BindTable(grid, result.Accepted)
    grid.SelectedIndex = 1
    window.Show()
    ExpectOriginal(grid)
    ' Neither the initial mount nor a repeat bind needs the source file.
    Data.BindTable(grid, result.Accepted)
    window.Refresh()
    ExpectOriginal(grid)
    CheckReadOnly(grid)
    ExpectFailure(window, grid, New Candidate("Too|Many|Headings", CsvCreate(2)))
    ExpectFailure(window, grid, New Candidate("Repeated|Repeated", CsvCreate(2)))
    ExpectFailure(window, grid, New Candidate("Blank| ", CsvCreate(2)))
    ExpectFailure(window, grid, Nothing)

    Dim refused = False
    Try
        Data.BindTable(grid, Data.ReadCsv("tests/fixtures/m0-data/broken.csv"))
    Catch err As Exception
        refused = True
    End Try
    If Not refused Then
        Throw "An unterminated CSV field replaced the working view"
    End If
    window.Refresh()
    ExpectOriginal(grid)
    CheckReadOnly(grid)
    Print "PASS invalid rebind and broken file rollback"

    Dim four = New Candidate("Record|Column|Raw|Reason", ParseCsv("3,Amount,TBC,invalid_decimal"))
    grid.SelectedIndex = 0
    Data.BindTable(grid, four)
    four.Headings[0] = "Changed"
    four.Cells = CsvCreate(4)
    window.Refresh()
    If grid.SelectedIndex <> -1 Or Join(grid.Columns, "|") <> "Record|Column|Raw|Reason" Or CsvCell(grid.Data, 0, 2) <> "TBC" Then
        Throw "Rebinding did not produce an independent snapshot"
    End If
    grid.SelectedIndex = 0
    Data.BindTable(grid, result.Accepted.Preview(2, 1))
    window.Refresh()
    If grid.SelectedIndex <> -1 Or grid.Columns.Length <> 2 Or CsvRows(grid.Data) <> 0 Or CsvColumns(grid.Data) <> 2 Then
        Throw "Empty replacement left stale cells, columns or selection"
    End If
    If Not grid.Unbind("Columns") Or grid.Unbind("Data") Then
        Throw "Unbinding Columns must detach both properties"
    End If
    grid.Columns = Split("Ref|Value", "|")
    grid.Data = ParseCsv("001,0.10")
    Print "PASS two to four columns, empty preview and unbind"

    Dim sheet = Data.ReadExcel("tests/fixtures/m0-data/tokens-1900.xlsx", "Small", 1)
    Dim converted = sheet.ConvertColumn("Amount", Data.ColumnKind.Decimal)
    Data.BindTable(grid, converted.DiagnosticsTable)
    window.Refresh()
    If Join(grid.Columns, "|") <> "Source|Sheet|Record|FirstLine|LastLine|Cell|Column|Raw|Code" Then
        Throw "Diagnostic headings changed"
    End If
    If CsvRows(grid.Data) <> 1 Or CsvCell(grid.Data, 0, 5) <> "B4" Or CsvCell(grid.Data, 0, 7) <> "TBC" Then
        Throw "Missing rejected token or worksheet coordinates"
    End If
    Dim tokens = Data.ReadExcel("tests/fixtures/m0-data/tokens-1900.xlsx", "Tokens", 2)
    Dim page = tokens.Preview(0, 3)
    Data.BindTable(grid, page)
    window.Refresh()
    If CsvCell(grid.Data, 0, 1) <> "90071992547409.93" Or CsvCell(grid.Data, 2, 1) <> "" Or Not page.Row(2).IsMissing("Value") Then
        Throw "A source token was rounded or a missing cell became zero"
    End If
    Print "PASS diagnostics, exact worksheet token and missing cell"

    Data.BindTable(grid, converted.Accepted)
    grid.SelectedIndex = 1
    CheckEditableConflict(grid, converted.Accepted)
    Print "PASS editable query conflicts in both directions"
Finally
    window.Close()
End Try
