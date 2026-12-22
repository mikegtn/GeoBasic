' Supply an existing XLSX or ODS workbook path, then the UI backend on separate lines.
' The Stations worksheet must have headers Station, Platforms and Total in row 1.
' For example, enter Bath, 3 and =B2*2 in row 2. Save a copy before running.
Dim workbook = New Database("Spreadsheet", ReadLine())
Dim backend = ReadLine()
workbook.Open()
Try
    Dim schema = New DBTable("Stations").Column("_Row", "Integer").Column("Station", "String").Column("Platforms", "Integer").Column("Total", "Integer").PrimaryKey("_Row")
    Dim stations = New DBQuery("Stations").Project(Split("_Row,Station,Platforms,Total", ",")).OrderBy("_Row")
    Dim window = New UIWindow("Spreadsheet editor", backend)
    window.LoadXml("<Window Width=""640"" Height=""400""><StackPanel><Label Text=""Edit Platforms in the grid or the form. Total follows the workbook formula.""/><DataGrid Name=""stations"" Height=""210""/><StackPanel Name=""editor""><Label Text=""Selected station platforms""/><TextBox Name=""platforms""/><Button Name=""save"" Text=""Save form""/></StackPanel><Button Name=""quit"" Text=""Close""/></StackPanel></Window>")
    Dim grid = window.Find("stations")
    Dim editor = window.Find("editor")
    Dim field = window.Find("platforms")
    grid.BindEditableQuery(workbook, stations, schema, Split("Platforms", ","))
    Dim fields = New Dictionary(Of String,String)()
    fields.Add("platforms", "Platforms")
    If CsvRows(grid.Data) = 0 Then
        Throw "The Stations worksheet requires at least one data row."
    End If
    grid.SelectedIndex = 0
    editor.BindForm(grid, fields)
    Try
        window.Show()
        If UCase(backend) = "HEADLESS" Then
            Dim original = ToInt(CsvCell(grid.Data, 0, 2))
            Dim proposal = grid.ProposeEdit(0, 2, ToStr(original + 1))
            Try
                Transaction
                    grid.CommitEdit(proposal)
                    Throw "Example rollback"
                End Transaction
            Catch err
                Print err.Message
            End Try
            window.Refresh()
            Print "Retained: " & CsvCell(grid.Data, 0, 2) & " | " & CsvCell(grid.Data, 0, 3)
            Transaction
                grid.CommitEdit(grid.ProposeEdit(0, 2, ToStr(original + 1)))
            End Transaction
            window.Refresh()
            editor.ReloadForm()
            Print "Saved: " & CsvCell(grid.Data, 0, 2) & " | " & CsvCell(grid.Data, 0, 3)
            field.Text = ToStr(original + 2)
            Transaction
                editor.CommitForm()
            End Transaction
            window.Refresh()
            editor.ReloadForm()
            Print "Form: " & CsvCell(grid.Data, 0, 2) & " | " & CsvCell(grid.Data, 0, 3)
        Else
            While window.IsOpen
                Try
                    Dim item = window.NextEvent()
                    If item <> Nothing Then
                        If item.Kind = "CellEdit" And item.Name = "stations" Then
                            If ToInt(item.Text) < 1 Then
                                Throw "At least one platform is required."
                            End If
                            Transaction
                                grid.CommitEdit(item)
                            End Transaction
                            window.Refresh()
                        End If
                        If item.Kind = "Click" And item.Name = "save" Then
                            If ToInt(field.Text) < 1 Then
                                Throw "At least one platform is required."
                            End If
                            Transaction
                                editor.CommitForm()
                            End Transaction
                            window.Refresh()
                            editor.ReloadForm()
                        End If
                        If item.Kind = "Click" And item.Name = "quit" Then
                            window.Close()
                        End If
                    End If
                Catch err
                    window.ShowDialog("Message", "Workbook edit rejected", err.Message)
                    window.Refresh()
                End Try
            End While
        End If
    Finally
        window.Close()
    End Try
Finally
    workbook.Close()
End Try
