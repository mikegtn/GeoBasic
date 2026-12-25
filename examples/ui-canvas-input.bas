' Run from the repository root with the source-built GeoBasic CLI.
Function ModifierPrefix(event As UIEvent) As String
    Dim prefix = ""
    If event.Control Then
        prefix = prefix & "Ctrl+"
    End If
    If event.Alt Then
        prefix = prefix & "Alt+"
    End If
    If event.Shift Then
        prefix = prefix & "Shift+"
    End If
    Return prefix
End Function

Dim window = New UIWindow("Canvas input", "Native")
Dim layout = "<Window Width=""600"" Height=""360""><StackPanel Spacing=""8"">"
layout = layout & "<Label Text=""Pause for coordinates. Click or Tab to focus the canvas for keys.""/>"
layout = layout & "<Canvas Name=""drawing"" Width=""560"" Height=""240""/>"
layout = layout & "<Label Name=""position"" Text=""Pointer position""/>"
layout = layout & "<Label Name=""input"" Text=""Last click or key""/>"
window.LoadXml(layout & "</StackPanel></Window>")

Dim drawing = window.Find("drawing")
Dim position = window.Find("position")
Dim input = window.Find("input")
Dim surface = New UICanvas(560, 240)
surface.Clear("#FFFFFF")
For x As Integer = 0 To 559 Step 40
    surface.DrawLine(x, 0, x, 239, "#CBD9E3")
Next x
For y As Integer = 0 To 239 Step 40
    surface.DrawLine(0, y, 559, y, "#CBD9E3")
Next y
surface.DrawLine(280, 0, 280, 239, "#176C80", 2)
surface.DrawLine(0, 120, 559, 120, "#176C80", 2)
drawing.Canvas = surface
drawing.TrackInput = True

Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing And event.Name = "drawing" Then
            Select Case event.Kind
                Case "Hover"
                    window.ShowTooltip(event, "Canvas position " & ToStr(event.X) & ", " & ToStr(event.Y))
                Case Else
                    If event.X <> Nothing And event.Y <> Nothing Then
                        position.Text = "Pointer position " & ToStr(event.X) & ", " & ToStr(event.Y)
                    End If
                    If event.Button <> "" Then
                        input.Text = event.Kind & " " & ModifierPrefix(event) & event.Button
                    End If
                    If event.Kind = "KeyDown" Then
                        input.Text = "Key " & ModifierPrefix(event) & event.Key
                    End If
                    window.Refresh()
            End Select
        End If
    End While
Finally
    window.Close()
End Try
