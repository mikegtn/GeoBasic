' Run from the repository root. Supply Windows, Tk, GTK or Qt on standard input.
Sub DrawRoute(surface As UICanvas)
    surface.Resize(720, 380, False)
    surface.ResetTransform()
    surface.Clear("#F3F6F5")
    surface.DrawRectangle(16, 16, 688, 348, "#FFFFFF", True)
    surface.DrawText("Route diagram", 38, 54, 24, "#243B45")
    surface.DrawText("Schematic example with logical pixel coordinates", 39, 82, 14, "#647780")
    For x As Integer = 40 To 680 Step 40
        surface.DrawLine(x, 104, x, 340, "#E9EEEC")
    Next x
    For y As Integer = 104 To 344 Step 40
        surface.DrawLine(40, y, 680, y, "#E9EEEC")
    Next y
    Dim xs = New Double[5]
    Dim ys = New Double[5]
    xs[0] = 85
    ys[0] = 275
    xs[1] = 190
    ys[1] = 205
    xs[2] = 320
    ys[2] = 230
    xs[3] = 468
    ys[3] = 140
    xs[4] = 631
    ys[4] = 178
    surface.DrawPolyline(xs, ys, "#267163", 5)
    For index As Integer = 0 To 4
        surface.DrawEllipse(xs[index] - 7, ys[index] - 7, 14, 14, "#267163", True)
        surface.DrawEllipse(xs[index] - 3, ys[index] - 3, 6, 6, "#FFFFFF", True)
    Next index
    surface.DrawText("Origin", 60, 305, 14, "#243B45")
    surface.DrawText("Junction", 285, 258, 14, "#243B45")
    surface.DrawText("Destination", 580, 210, 14, "#243B45")
    surface.PushTransform()
    surface.Translate(651, 315)
    surface.DrawLine(0, 14, 0, -14, "#243B45", 2)
    surface.DrawLine(-7, -5, 0, -14, "#243B45", 2)
    surface.DrawLine(7, -5, 0, -14, "#243B45", 2)
    surface.DrawText("N", -5, -20, 12, "#243B45")
    surface.PopTransform()
End Sub

Dim window = New UIWindow("Canvas and secrets", ReadLine())
window.LoadFile("examples/ui-canvas.xml")
Dim canvas = New UICanvas(720, 380)
window.Find("drawing").Canvas = canvas
Dim status = window.Find("status")
DrawRoute(canvas)
Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing Then
            If event.Kind = "Click" Then
                Try
                    If event.Name = "drawing" Then
                        If event.X <> Nothing And event.Y <> Nothing Then
                            status.Text = "Canvas coordinates: " & ToStr(event.X) & ", " & ToStr(event.Y)
                        End If
                    End If
                    If event.Name = "demo" Then
                        DrawRoute(canvas)
                        status.Text = "Route redrawn."
                    End If
                    If event.Name = "open" Then
                        Dim path = window.ShowDialog("OpenFile", "Open image")
                        If path <> "" Then
                            canvas.Load(path)
                            status.Text = "Image " & ToStr(canvas.Width) & " × " & ToStr(canvas.Height)
                        End If
                    End If
                    If event.Name = "save" Then
                        Dim path = window.ShowDialog("SaveFile", "Save picture", "drawing.png")
                        If path <> "" Then
                            canvas.Save(path)
                            status.Text = "Image saved."
                        End If
                    End If
                    If event.Name = "password" Then
                        Dim password = window.ShowSecret("Password", "Enter a secret")
                        If password = Nothing Then
                            status.Text = "Password entry cancelled."
                        Else
                            status.Text = "Password accepted."
                        End If
                    End If
                    If event.Name = "mfa" Then
                        Dim code = window.ShowSecret("Verification", "Enter a six-digit code", "######", True, False)
                        If code = Nothing Then
                            status.Text = "Code entry cancelled."
                        Else
                            status.Text = "Code accepted."
                        End If
                    End If
                    If event.Name = "close" Then
                        window.Close()
                    End If
                Catch problem
                    status.Text = problem.Message
                End Try
                If window.IsOpen Then
                    window.Refresh()
                End If
            End If
        End If
    End While
Finally
    window.Close()
End Try
