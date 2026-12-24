' Run from the directory containing designed-ui.xml, or select a saved layout when prompted.

Function ChooseLayout(defaultPath As String) As String
    If FileExists(defaultPath) Then
        Return defaultPath
    End If

    Dim picker = New UIWindow("Open GeoBasic layout", "Native")
    Try
        picker.Show()
        Return picker.ShowDialog("OpenFile", "Open GeoBasic XML layout", defaultPath)
    Finally
        picker.Close()
    End Try
End Function

Sub ViewLayout(path As String, backend As String)
    Dim window = New UIWindow("GeoBasic layout", backend)
    Try
        window.LoadFile(path)
    Catch problem As Exception
        Throw "Cannot load " & path & ". " & problem.Message
    End Try

    Try
        window.Show()
        Print "Loaded " & window.Title
        If LCase(window.Backend) <> "headless" Then
            While window.IsOpen
                Dim event = window.NextEvent()
                If event <> Nothing And event.Kind = "Click" Then
                    ' Handle a particular control by testing event.Name here.
                    Print "Clicked " & event.Name
                End If
            End While
        End If
    Finally
        window.Close()
    End Try
End Sub

Dim path = ChooseLayout(FullPath("designed-ui.xml"))
If path = "" Then
    Print "Save designed-ui.xml with the UI designer or choose another saved XML layout."
Else
    ViewLayout(path, "Native")
End If
