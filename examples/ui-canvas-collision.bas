' Keep one CollisionTracker per pair. Coordinates refer to the raster, including when the window resizes.
' geobasic run examples/ui-canvas-collision.bas --headless
Type Aabb
    Id As String
    X As Integer
    Y As Integer
    Width As Integer
    Height As Integer
End Type

Type Contact
    Phase As String
    FirstId As String
    SecondId As String
    HasOverlap As Boolean
    X As Double
    Y As Double
End Type

Class CollisionTracker
    Private inside As Boolean
    Private visited As Boolean

    Public Function Check(first As Aabb, second As Aabb) As Contact
        Dim hit As Contact
        hit.FirstId = first.Id
        hit.SecondId = second.Id
        Dim leftEdge = Max(first.X, second.X)
        Dim topEdge = Max(first.Y, second.Y)
        Dim rightEdge = Min(first.X + first.Width, second.X + second.Width)
        Dim bottomEdge = Min(first.Y + first.Height, second.Y + second.Height)

        If rightEdge <= leftEdge Or bottomEdge <= topEdge Then
            hit.Phase = "Separated"
            If Me.inside Then
                hit.Phase = "Left"
            End If
            Me.inside = False
            Return hit
        End If

        If Me.inside Then
            hit.Phase = "Overlapping"
        ElseIf Me.visited Then
            hit.Phase = "Reentered"
        Else
            hit.Phase = "Entered"
        End If
        Me.inside = True
        Me.visited = True
        hit.HasOverlap = True
        hit.X = (leftEdge + rightEdge) / 2
        hit.Y = (topEdge + bottomEdge) / 2
        Return hit
    End Function
End Class

Function MakeBox(id As String, x As Integer, y As Integer, width As Integer, height As Integer) As Aabb
    Dim box As Aabb
    box.Id = id
    box.X = x
    box.Y = y
    box.Width = width
    box.Height = height
    Return box
End Function

Sub RequireContact(contact As Contact, phase As String, x As Double, y As Double)
    If contact.Phase <> phase Or contact.FirstId <> "Mover" Or contact.SecondId <> "Gate" Then
        Throw "Unexpected collision phase or pair: " & contact.Phase
    End If
    If contact.X <> x Or contact.Y <> y Then
        Throw "Unexpected overlap midpoint for " & phase
    End If
    Dim overlaps = phase = "Entered" Or phase = "Overlapping" Or phase = "Reentered"
    If contact.HasOverlap <> overlaps Then
        Throw "Unexpected overlap flag for " & phase
    End If
End Sub

Sub VerifyCollisions()
    Dim tracker = New CollisionTracker()
    Dim mover = MakeBox("Mover", 10, 12, 10, 10)
    Dim gate = MakeBox("Gate", 20, 10, 20, 20)
    RequireContact(tracker.Check(mover, gate), "Separated", 0, 0)
    mover.X = 19
    RequireContact(tracker.Check(mover, gate), "Entered", 24.5, 17)
    mover.X = 25
    RequireContact(tracker.Check(mover, gate), "Overlapping", 30, 17)
    mover.X = 40
    RequireContact(tracker.Check(mover, gate), "Left", 0, 0)
    mover.X = 41
    RequireContact(tracker.Check(mover, gate), "Separated", 0, 0)
    mover.X = 38
    Dim reentry = tracker.Check(mover, gate)
    RequireContact(reentry, "Reentered", 39, 17)
    Dim surface = New UICanvas(600, 240)
    DrawScene(surface, mover, gate, reentry)
    If surface.GetPixel(39, 17) <> "#FF8C2319" Then
        Throw "The marker was not drawn at the overlap midpoint."
    End If
    mover.Y = 30
    RequireContact(tracker.Check(mover, gate), "Left", 0, 0)
    Print "PASS edge touch, entry, continued overlap, exit and re-entry"
End Sub

Sub DrawScene(surface As UICanvas, mover As Aabb, gate As Aabb, hit As Contact)
    surface.Clear("#F0F4F5")
    surface.DrawRectangle(gate.X, gate.Y, gate.Width, gate.Height, "#D3E5D7", True)
    surface.DrawRectangle(gate.X, gate.Y, gate.Width, gate.Height, "#276747", False, 2)
    surface.DrawRectangle(mover.X, mover.Y, mover.Width, mover.Height, "#2B5891", True)
    surface.DrawText(gate.Id, gate.X, gate.Y - 10, 15, "#213345")
    surface.DrawText(mover.Id, mover.X + 9, mover.Y + 28, 15, "#FFFFFF")
    Dim caption = hit.FirstId & " / " & hit.SecondId & "   " & hit.Phase
    If hit.HasOverlap Then
        surface.DrawEllipse(hit.X - 5, hit.Y - 5, 10, 10, "#8C2319", True)
        caption &= $"  ({hit.X}, {hit.Y})"
    End If
    surface.DrawText(caption, 16, 221, 16, "#213345")
End Sub

Sub ShowDemo(backend As String)
    Dim window = New UIWindow("Canvas collision", backend)
    window.LoadXml("<Window Width=""640"" Height=""280"" Responsive=""True""><Canvas Name=""scene"" Width=""600"" Height=""240""/></Window>")
    Dim surface = New UICanvas(600, 240)
    window.Find("scene").Canvas = surface
    Dim mover = MakeBox("Mover", 20, 94, 70, 59)
    Dim gate = MakeBox("Gate", 270, 75, 105, 99)
    Dim direction = 6
    Dim tracker = New CollisionTracker()
    Try
        DrawScene(surface, mover, gate, tracker.Check(mover, gate))
        window.Show()
        While window.IsOpen
            window.NextEvent(0.035)
            If Not window.IsOpen Then
                Exit While
            End If
            mover.X += direction
            If mover.X <= 20 Or mover.X + mover.Width >= surface.Width - 20 Then
                direction = -direction
            End If
            DrawScene(surface, mover, gate, tracker.Check(mover, gate))
            window.Refresh()
        End While
    Finally
        window.Close()
    End Try
End Sub

Dim args = Arguments()
If args.Length = 0 Then
    ShowDemo("Native")
ElseIf args[0] = "--headless" Then
    VerifyCollisions()
Else
    ShowDemo(args[0])
End If
