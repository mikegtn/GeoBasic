' Run from the GeoBasic repository root and resize the window. Responsive="True" in
' ui-responsive.xml lets the text box, list and table use the space.
Function CreateStations() As CsvTable
    Dim stations = CsvCreate(3)
    For Each entry In Split("Swindon,SWI,Main line|Chippenham,CPM,Main line|Bath Spa,BTH,Main line|Keynsham,KYN,Main line|Bristol Temple Meads,BRI,Main line", "|")
        stations = CsvAppendRow(stations, Split(entry, ","))
    Next
    For Each entry In Split("Montpelier,MTP,Severn Beach|Clifton Down,CFN,Severn Beach|Avonmouth,AVN,Severn Beach|Severn Beach,SVB,Severn Beach", "|")
        stations = CsvAppendRow(stations, Split(entry, ","))
    Next
    For Each entry In Split("Nailsea and Backwell,NLS,Weston-super-Mare|Yatton,YAT,Weston-super-Mare|Worle,WOR,Weston-super-Mare|Weston-super-Mare,WSM,Weston-super-Mare", "|")
        stations = CsvAppendRow(stations, Split(entry, ","))
    Next
    Return stations
End Function

Function FindStations(stations As CsvTable, query As String, route As String) As CsvTable
    Dim found = CsvCreate(3)
    For row As Integer = 0 To CsvRows(stations) - 1
        If InStr(LCase(CsvCell(stations, row, 0)), LCase(query)) > 0 Or query = "" Then
            If route = "All routes" Or CsvCell(stations, row, 2) = route Then
                found = CsvAppendRow(found, CsvRow(stations, row))
            End If
        End If
    Next
    Return found
End Function

Dim stations = CreateStations()
Dim window = New UIWindow("Stations", "Native")
window.LoadFile("examples/ui-responsive.xml")
Dim routes = window.Find("routes")
routes.SelectedIndex = 0
window.Find("stations").Data = stations
window.Find("status").Text = ToStr(CsvRows(stations)) & " stations"

Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing Then
            If event.Name = "close" Then
                window.Close()
            Else
                If event.Name = "clear" Then
                    window.Find("query").Text = ""
                    routes.SelectedIndex = 0
                End If
                Dim found = FindStations(stations, window.Find("query").Text, routes.SelectedText)
                window.Find("stations").Data = found
                window.Find("status").Text = ToStr(CsvRows(found)) & " stations"
            End If
        End If
    End While
Finally
    window.Close()
End Try
