' Run in an interactive terminal from the repository root.
' dotnet run --project src/GeoBasic.Cli -- run examples/ui-terminal.bas

Dim window = New UIWindow("Station enquiry", "Terminal")
Dim layout = "<StackPanel Spacing=""1"">"
layout = layout & "<Label Text=""Station""/>"
layout = layout & "<TextBox Name=""station"" Text=""Bath Spa""/>"
layout = layout & "<Label Text=""Direction""/>"
layout = layout & "<ComboBox Name=""direction"" Items=""Departures|Arrivals"" SelectedIndex=""0""/>"
layout = layout & "<CheckBox Name=""express"" Text=""Express services only""/>"
layout = layout & "<StackPanel Orientation=""Horizontal"" Spacing=""1"">"
layout = layout & "<Button Name=""submit"" Text=""Show selection""/>"
layout = layout & "<Button Name=""close"" Text=""Close""/>"
layout = layout & "</StackPanel>"
layout = layout & "<Label Name=""status""/>"
window.LoadXml(layout & "</StackPanel>")

Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing And event.Kind = "Click" Then
            If event.Name = "submit" Then
                Dim station = Trim(window.Find("station").Text)
                Dim status = window.Find("status")
                If station = "" Then
                    status.Text = "Enter a station name."
                Else
                    status.Text = window.Find("direction").SelectedText & " at " & station
                    If window.Find("express").Checked Then
                        status.Text = status.Text & " (express services only)"
                    End If
                End If
                window.Refresh()
            End If
            If event.Name = "close" Then
                window.Close()
            End If
        End If
    End While
Finally
    window.Close()
End Try
