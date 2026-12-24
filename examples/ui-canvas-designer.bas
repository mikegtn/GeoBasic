' Run with geobasic run examples/ui-canvas-designer.bas.
' Choose a cell, edit its properties and select Apply.
' Save XML exports a UIWindow layout and, optionally, a BASIC skeleton.
' Open XML restores a saved design.

Class DesignControl
    Public Kind As String
    Public Name As String
    Public Text As String
End Class

Class DesignLayout
    Public Title As String
    Public Controls As DesignControl[]
End Class

Function XmlAttribute(value As String) As String
    Dim escaped = Replace(value, "&", "&amp;")
    escaped = Replace(escaped, "<", "&lt;")
    escaped = Replace(escaped, ">", "&gt;")
    escaped = Replace(escaped, """", "&quot;")
    escaped = Replace(escaped, CharFromCode(9), "&#9;")
    escaped = Replace(escaped, CharFromCode(10), "&#10;")
    Return Replace(escaped, CharFromCode(13), "&#13;")
End Function

Function LayoutXml(controls As DesignControl[], title As String) As String
    Dim newline = CharFromCode(10)
    Dim xml = "<Window Title=""" & XmlAttribute(title) & """ Width=""680"" Height=""340"">" & newline
    xml = xml & "  <Grid Width=""640"" Height=""288"" Spacing=""0"">" & newline
    For index As Integer = 0 To controls.Length - 1
        Dim control = controls[index]
        Dim position = " Row=""" & ToStr(index \ 4) & """ Column=""" & ToStr(index Mod 4) & """"
        position = position & " Width=""160"" Height=""48"""
        If control = Nothing Then
            ' An empty label reserves the cell on each native backend.
            xml = xml & "    <Label" & position & " />" & newline
        Else
            Dim text = " Text=""" & XmlAttribute(control.Text) & """"
            Dim name = " Name=""" & XmlAttribute(control.Name) & """"
            xml = xml & "    <" & control.Kind & name & text & position & " />" & newline
        End If
    Next index
    Return xml & "  </Grid>" & newline & "</Window>" & newline
End Function

Function LoadLayout(path As String) As DesignLayout
    Dim window = New UIWindow("Designed UI", "Headless")
    Try
        window.LoadFile(path)
        Dim children = window.Root.Children
        If children.Length <> 1 Or children[0].Kind <> "Grid" Then
            Throw "Open a layout with a single designer grid."
        End If
        Dim grid = children[0]
        If window.Width <> 680 Or window.Height <> 340 Or grid.Width <> 640 Or grid.Height <> 288 Or grid.Spacing <> 0 Then
            Throw "Open a layout with the canvas designer's 4 by 6 grid."
        End If
        If grid.Name <> "" Or Not grid.Enabled Or Not grid.Visible Then
            Throw "Open a layout with an unnamed, visible and enabled designer grid."
        End If

        Dim layout = New DesignLayout()
        layout.Title = window.Title
        layout.Controls = New DesignControl[24]
        Dim occupied = New Boolean[24]
        For Each element In grid.Children
            If element.Kind <> "Label" And element.Kind <> "TextBox" And element.Kind <> "Button" And element.Kind <> "CheckBox" Then
                Throw "The designer cannot edit a " & element.Kind & " control."
            End If
            If element.Row >= 6 Or element.Column >= 4 Or element.RowSpan <> 1 Or element.ColumnSpan <> 1 Then
                Throw "Each control must occupy one cell inside the 4 by 6 grid."
            End If
            If element.Width <> 160 Or element.Height <> 48 Or Not element.Enabled Or Not element.Visible Or element.Checked Then
                Throw "The designer requires visible, enabled controls with standard cell sizes and unticked check boxes."
            End If
            Dim index = element.Row * 4 + element.Column
            If occupied[index] Then
                Throw "The layout has more than one control in " & CellDescription(index) & "."
            End If
            occupied[index] = True

            ' Empty labels in an export reserve the grid's cells.
            If element.Kind <> "Label" Or element.Name <> "" Or element.Text <> "" Then
                If Trim(element.Name) = "" Then
                    Throw "A control in " & CellDescription(index) & " needs a name."
                End If
                Dim control = New DesignControl()
                control.Kind = element.Kind
                control.Name = element.Name
                control.Text = element.Text
                layout.Controls[index] = control
            End If
        Next element
        Return layout
    Finally
        window.Close()
    End Try
End Function

Function EditorXml() As String
    Dim xml = "<Window Title=""GeoBasic UI designer"" Width=""690"" Height=""515"">"
    xml = xml & "<StackPanel Spacing=""7"">"
    xml = xml & "<StackPanel Orientation=""Horizontal"" Spacing=""8"">"
    xml = xml & "<Label Text=""Window title"" Width=""105""/><TextBox Name=""title"" Text=""Designed UI"" Width=""430""/>"
    xml = xml & "</StackPanel>"
    xml = xml & "<Label Text=""Choose a cell and select Apply to place a control. Drag a placed control to move it.""/>"
    xml = xml & "<Canvas Name=""design"" Height=""288"" TrackInput=""True""/>"
    xml = xml & "<Grid Spacing=""5"" Height=""60"">"
    xml = xml & "<Label Text=""Row"" Row=""0"" Column=""0"" Width=""64""/>"
    xml = xml & "<Label Text=""Column"" Row=""0"" Column=""1"" Width=""64""/>"
    xml = xml & "<Label Text=""Control type"" Row=""0"" Column=""2"" Width=""110""/>"
    xml = xml & "<Label Text=""Control name"" Row=""0"" Column=""3"" Width=""150""/>"
    xml = xml & "<Label Text=""Control text"" Row=""0"" Column=""4"" Width=""220""/>"
    xml = xml & "<ComboBox Name=""row"" Items=""1|2|3|4|5|6"" Row=""1"" Column=""0"" Width=""64""/>"
    xml = xml & "<ComboBox Name=""column"" Items=""1|2|3|4"" Row=""1"" Column=""1"" Width=""64""/>"
    xml = xml & "<ComboBox Name=""kind"" Items=""Label|TextBox|Button|CheckBox"" Row=""1"" Column=""2"" Width=""110""/>"
    xml = xml & "<TextBox Name=""name"" Row=""1"" Column=""3"" Width=""150""/>"
    xml = xml & "<TextBox Name=""caption"" Row=""1"" Column=""4"" Width=""220""/>"
    xml = xml & "</Grid>"
    xml = xml & "<StackPanel Orientation=""Horizontal"" Spacing=""8"">"
    xml = xml & "<Button Name=""apply"" Text=""Apply"" Width=""105""/>"
    xml = xml & "<Button Name=""delete"" Text=""Delete"" Width=""105""/>"
    xml = xml & "<Button Name=""open"" Text=""Open XML"" Width=""115""/>"
    xml = xml & "<Button Name=""save"" Text=""Save XML"" Width=""115""/>"
    xml = xml & "<CheckBox Name=""exportBasic"" Text=""Export BASIC skeleton"" Width=""185""/>"
    xml = xml & "</StackPanel>"
    xml = xml & "<Label Name=""status""/>"
    Return xml & "</StackPanel></Window>"
End Function

Sub DrawDesign(canvas As UICanvas, controls As DesignControl[], selected As Integer)
    canvas.Clear("#FFFFFF")
    For index As Integer = 0 To controls.Length - 1
        Dim x = (index Mod 4) * 160
        Dim y = (index \ 4) * 48
        Dim control = controls[index]
        canvas.DrawRectangle(x + 1, y + 1, 158, 46, "#EEF2F6", True)
        If control <> Nothing Then
            Dim caption = control.Text
            If caption = "" Then
                caption = control.Name
            End If
            If Len(caption) > 13 Then
                ' Keep UTF-16 surrogate pairs intact at the preview boundary.
                Dim boundary = CharCode(Mid(caption, 13, 1))
                Dim length = 13
                If boundary >= 55296 And boundary <= 56319 Then
                    length = 12
                End If
                caption = Left(caption, length) & "..."
            End If
            canvas.DrawRectangle(x + 3, y + 3, 154, 42, "#FFFFFF", True)
            canvas.DrawText(control.Kind, x + 10, y + 17, 12, "#315A80")
            canvas.DrawText(caption, x + 10, y + 36, 15, "#152B40")
        End If
        If index = selected Then
            canvas.DrawRectangle(x + 2, y + 2, 156, 44, "#0049A1", False, 3)
        End If
    Next index
End Sub

Function CanvasCell(event As UIEvent) As Integer
    If event.X = Nothing Or event.Y = Nothing Then
        Return -1
    End If
    Dim x = ToInt(event.X)
    Dim y = ToInt(event.Y)
    If x < 0 Or x >= 640 Or y < 0 Or y >= 288 Then
        Return -1
    End If
    Return (y \ 48) * 4 + (x \ 160)
End Function

Sub DrawMovePreview(canvas As UICanvas, controls As DesignControl[], selected As Integer, destination As Integer)
    DrawDesign(canvas, controls, selected)
    If destination >= 0 Then
        Dim colour = "#18764C"
        If controls[destination] <> Nothing Then
            colour = "#A82320"
        End If
        canvas.DrawRectangle((destination Mod 4) * 160 + 5, (destination \ 4) * 48 + 5, 150, 38, colour, False, 3)
    End If
End Sub

Function CellDescription(index As Integer) As String
    Return "row " & ToStr(index \ 4 + 1) & ", column " & ToStr(index Mod 4 + 1)
End Function

Sub SelectCell(window As UIWindow, controls As DesignControl[], index As Integer)
    window.Find("row").SelectedIndex = index \ 4
    window.Find("column").SelectedIndex = index Mod 4
    Dim kind = window.Find("kind")
    Dim control = controls[index]
    Dim status = window.Find("status")
    If control = Nothing Then
        kind.SelectedIndex = 0
        window.Find("name").Text = "control" & ToStr(index + 1)
        window.Find("caption").Text = ""
        status.Text = "Row " & ToStr(index \ 4 + 1) & ", column " & ToStr(index Mod 4 + 1) & " is empty."
        Return
    End If
    Dim kinds = kind.Items
    For choice As Integer = 0 To kinds.Length - 1
        If kinds[choice] = control.Kind Then
            kind.SelectedIndex = choice
        End If
    Next choice
    window.Find("name").Text = control.Name
    window.Find("caption").Text = control.Text
    status.Text = "Selected " & control.Name & " in " & CellDescription(index) & "."
End Sub

Sub ApplyControl(window As UIWindow, controls As DesignControl[], selected As Integer)
    Dim name = Trim(window.Find("name").Text)
    If name = "" Then
        Throw "Enter a control name."
    End If
    For index As Integer = 0 To controls.Length - 1
        If index <> selected And controls[index] <> Nothing Then
            If UCase(controls[index].Name) = UCase(name) Then
                Throw "A control already uses the name " & name & "."
            End If
        End If
    Next index

    Dim control = New DesignControl()
    control.Kind = window.Find("kind").SelectedText
    control.Name = name
    control.Text = window.Find("caption").Text
    controls[selected] = control
    window.Find("name").Text = name
    window.Find("status").Text = "Placed " & name & " in " & CellDescription(selected) & "."
End Sub

Function HasPendingControl(window As UIWindow, control As DesignControl, index As Integer) As Boolean
    Dim kind = "Label"
    Dim name = "control" & ToStr(index + 1)
    Dim caption = ""
    If control <> Nothing Then
        kind = control.Kind
        name = control.Name
        caption = control.Text
    End If
    Return window.Find("kind").SelectedText <> kind Or window.Find("name").Text <> name Or window.Find("caption").Text <> caption
End Function

Function MoveControl(window As UIWindow, controls As DesignControl[], source As Integer, destination As Integer, selected As Integer) As Integer
    Dim status = window.Find("status")
    If destination < 0 Or controls[source] = Nothing Then
        status.Text = "Drag cancelled."
        Return selected
    End If
    If source = destination Then
        status.Text = "Selected " & controls[source].Name & " in " & CellDescription(source) & "."
        Return selected
    End If
    If controls[destination] <> Nothing Then
        status.Text = "The destination in " & CellDescription(destination) & " is occupied."
        Return selected
    End If
    If selected = destination And HasPendingControl(window, Nothing, selected) Then
        status.Text = "Apply or discard the draft in " & CellDescription(destination) & " before moving a control there."
        Return selected
    End If

    controls[destination] = controls[source]
    controls[source] = Nothing
    If selected = source Then
        selected = destination
        ' Move the selected cell without reloading its inspector draft.
        window.Find("row").SelectedIndex = selected \ 4
        window.Find("column").SelectedIndex = selected Mod 4
    Else
        If selected = destination Then
            SelectCell(window, controls, selected)
        End If
    End If
    status.Text = "Moved " & controls[destination].Name & " to " & CellDescription(destination) & "."
    Return selected
End Function

Function BasicString(value As String) As String
    Dim quote = CharFromCode(34)
    Dim escaped = Replace(value, quote, quote & quote)
    ' Express line endings as character codes so the generated source stays valid.
    escaped = Replace(escaped, CharFromCode(13), quote & " & CharFromCode(13) & " & quote)
    escaped = Replace(escaped, CharFromCode(10), quote & " & CharFromCode(10) & " & quote)
    Return quote & escaped & quote
End Function

Function EventGuard(control As DesignControl, parenthesised As Boolean) As String
    Dim kind = "Change"
    If control.Kind = "Button" Then
        kind = "Click"
    End If
    Dim name = BasicString(control.Name)
    If parenthesised Then
        name = "(" & name & ")"
    End If
    Return "If event.Kind = " & BasicString(kind) & " And event.Name = " & name & " Then"
End Function

Function EventStub(control As DesignControl, newline As String) As String
    Dim note = "Use event.Text to handle the new text."
    If control.Kind = "Button" Then
        note = "Handle the button click."
    End If
    If control.Kind = "CheckBox" Then
        note = "Use event.Checked to handle the new check box state."
    End If
    Return "    " & EventGuard(control, True) & newline & "        ' TODO: " & note & newline & "    End If" & newline & newline
End Function

Function StubMarker() As String
    Return "' GeoBasic designer inserts new event stubs here."
End Function

Function SkeletonSource(layoutName As String, controls As DesignControl[]) As String
    Dim newline = CharFromCode(10)
    Dim source = "' Keep the XML beside this program and run GeoBasic from that folder." & newline & newline
    source = source & "Sub HandleEvent(window As UIWindow, event As UIEvent)" & newline
    source = source & "    If event = Nothing Then" & newline
    source = source & "        Return" & newline
    source = source & "    End If" & newline & newline
    For Each control In controls
        If control <> Nothing And control.Kind <> "Label" Then
            source = source & EventStub(control, newline)
        End If
    Next control
    source = source & "    " & StubMarker() & newline & newline
    source = source & "    If event.Kind = ""Close"" Then" & newline
    source = source & "        ' TODO: Handle the window closing." & newline
    source = source & "        Return" & newline
    source = source & "    End If" & newline
    source = source & "End Sub" & newline & newline
    source = source & "Dim window = New UIWindow(""Designed UI"")" & newline
    source = source & "Try" & newline
    source = source & "    window.LoadFile(" & BasicString(layoutName) & ")" & newline
    source = source & "    window.Show()" & newline
    source = source & "    While window.IsOpen" & newline
    source = source & "        HandleEvent(window, window.NextEvent())" & newline
    source = source & "    End While" & newline
    source = source & "Finally" & newline
    source = source & "    window.Close()" & newline
    Return source & "End Try" & newline
End Function

Function EventLineKey(line As String) As String
    ' BASIC keywords are case-insensitive, while event names are string values.
    Dim key = ""
    Dim quoted = False
    For index As Integer = 1 To Len(line)
        Dim character = Mid(line, index, 1)
        If character = """" Then
            quoted = Not quoted
            key = key & character
        Else
            If quoted Then
                key = key & character
            Else
                If character = "'" Then
                    Return key
                End If
                If Not CharIsWhitespace(character) Then
                    key = key & LCase(character)
                End If
            End If
        End If
    Next index
    Return key
End Function

Function MergeSkeletonSource(source As String, controls As DesignControl[]) As String?
    Dim lf = CharFromCode(10)
    Dim cr = CharFromCode(13)
    Dim signature = "subhandleevent(windowasuiwindow,eventasuievent"
    Dim closeGuard = EventLineKey("If event.Kind = ""Close"" Then")
    Dim headers = New List(Of String)()
    Dim position = 1
    Dim inHandler = False
    Dim completeHandler = False
    Dim legacy = False
    Dim markerAt = 0
    Dim closeAt = 0
    Dim closeCount = 0
    Dim markerNewline = lf
    Dim closeNewline = lf
    For Each line In Split(source, lf)
        Dim trimmed = Trim(line)
        If position = 1 And Left(trimmed, 1) = CharFromCode(65279) Then
            trimmed = Trim(Mid(trimmed, 2, Len(trimmed)))
        End If
        Dim prefix = LCase(Left(trimmed, 3))
        Dim key = ""
        If prefix = "sub" Or (inHandler And (prefix = "end" Or Left(prefix, 2) = "if")) Then
            key = EventLineKey(trimmed)
        End If
        If trimmed = "' Keep the XML beside this program and run GeoBasic from that folder." Then
            legacy = True
        End If
        If Left(key, Len(signature) + 1) = signature & ")" Or Left(key, Len(signature) + 1) = signature & "," Then
            If inHandler Or completeHandler Then
                Return Nothing
            End If
            inHandler = True
        End If
        If inHandler Then
            Dim newline = lf
            If Right(line, 1) = cr Then
                newline = cr & lf
            End If
            If trimmed = StubMarker() Then
                If markerAt <> 0 Then
                    Return Nothing
                End If
                markerAt = position
                markerNewline = newline
            End If
            If key = closeGuard Then
                closeAt = position
                closeCount = closeCount + 1
                closeNewline = newline
            End If
            If Left(key, 2) = "if" Then
                headers.Add(key)
            End If
            If key = "endsub" Then
                inHandler = False
                completeHandler = True
            End If
        End If
        position = position + Len(line) + 1
    Next line
    If Not completeHandler Or (markerAt = 0 And (Not legacy Or closeCount <> 1)) Then
        Return Nothing
    End If

    Dim insertAt = markerAt
    Dim newline = markerNewline
    If insertAt = 0 Then
        insertAt = closeAt
        newline = closeNewline
    End If
    Dim stubs = ""
    For Each control In controls
        If control <> Nothing And control.Kind <> "Label" Then
            If Not headers.Contains(EventLineKey(EventGuard(control, True))) And Not headers.Contains(EventLineKey(EventGuard(control, False))) Then
                stubs = stubs & EventStub(control, newline)
            End If
        End If
    Next control
    If stubs = "" Then
        Return source
    End If
    If markerAt = 0 Then
        stubs = stubs & "    " & StubMarker() & newline & newline
    End If
    ' Insert between existing lines without reformatting any of the user's source.
    Return Left(source, insertAt - 1) & stubs & Mid(source, insertAt, Len(source))
End Function

Sub SaveSkeleton(window As UIWindow, xmlPath As String, controls As DesignControl[])
    Dim basicPath = xmlPath & ".bas"
    If LCase(Right(xmlPath, 4)) = ".xml" Then
        basicPath = Left(xmlPath, Len(xmlPath) - 4) & ".bas"
    End If
    Dim status = window.Find("status")
    Try
        If FileExists(basicPath) Then
            Dim original = ReadBinary(basicPath)
            Dim source = BinaryUtf8Text(original)
            Dim updated = MergeSkeletonSource(source, controls)
            If updated = Nothing Then
                status.Text = "XML saved. Add event stubs manually in the existing BASIC file."
                Return
            End If
            If updated = source Then
                status.Text = "XML saved. BASIC event stubs are up to date."
                Return
            End If
            If Not BinaryEquals(original, ReadBinary(basicPath)) Then
                Throw "The BASIC file changed during export. Save XML again to retry."
            End If
            Dim merged = BinaryUtf8(ToStr(updated))
            merged.Save(basicPath)
            status.Text = "Saved XML and added new BASIC event stubs."
            Return
        End If

        ' Use the host's path separator and keep the generated program portable.
        Dim samplePath = FullPath("layout.xml")
        Dim separator = Mid(samplePath, Len(samplePath) - Len("layout.xml"), 1)
        Dim parts = Split(xmlPath, separator)
        Dim layoutName = parts[parts.Length - 1]
        Dim skeleton = BinaryUtf8(SkeletonSource(layoutName, controls))
        skeleton.Save(basicPath)
        status.Text = "Saved XML and BASIC skeleton."
    Catch problem
        status.Text = "XML saved. BASIC export failed. " & problem.Message
    End Try
End Sub

Function SaveLayout(window As UIWindow, xml As String, initialPath As String) As String
    ' Check the markup using the same parser as programs that load the file.
    Dim validationWindow = New UIWindow("Validate layout", "Headless")
    Try
        validationWindow.LoadXml(xml)
    Finally
        validationWindow.Close()
    End Try

    Dim path = window.ShowDialog("SaveFile", "Save UI XML", initialPath)
    If path <> "" Then
        WriteText(path, xml)
        window.Find("status").Text = "Saved " & path
    End If
    Return path
End Function

Dim designer = New UIWindow("GeoBasic UI designer")
designer.LoadXml(EditorXml())
Dim canvas = New UICanvas(640, 288)
designer.Find("design").Canvas = canvas
Dim controls = New DesignControl[24]
Dim selected = 0
Dim dragSource = -1
Dim dragDestination = -1
Dim layoutPath = FullPath("designed-ui.xml")
Dim savedXml = LayoutXml(controls, designer.Find("title").Text)
SelectCell(designer, controls, selected)
DrawDesign(canvas, controls, selected)

Try
    designer.Show()
    While designer.IsOpen
        Dim event = designer.NextEvent()
        If event <> Nothing And designer.IsOpen Then
            Dim nextCell = selected
            If event.Kind = "Change" And (event.Name = "row" Or event.Name = "column") Then
                Dim row = designer.Find("row").SelectedIndex
                Dim column = designer.Find("column").SelectedIndex
                If row >= 0 And column >= 0 Then
                    nextCell = row * 4 + column
                End If
            End If
            If event.Name = "design" Then
                Select Case event.Kind
                    Case "Click"
                        Dim cell = CanvasCell(event)
                        If cell >= 0 Then
                            nextCell = cell
                        End If
                    Case "Hover"
                        Dim cell = CanvasCell(event)
                        If cell >= 0 And controls[cell] <> Nothing Then
                            Dim control = controls[cell]
                            Dim tooltip = control.Name & " (" & control.Kind & ")"
                            If control.Text <> "" Then
                                tooltip = tooltip & ". " & control.Text
                            End If
                            designer.ShowTooltip(event, tooltip)
                        End If
                    Case "DragStart"
                        Dim cell = CanvasCell(event)
                        If cell >= 0 And controls[cell] <> Nothing Then
                            dragSource = cell
                            dragDestination = -1
                        End If
                    Case "DragMove"
                        If dragSource >= 0 Then
                            Dim cell = CanvasCell(event)
                            If cell = dragSource Then
                                cell = -1
                            End If
                            If cell <> dragDestination Then
                                dragDestination = cell
                                DrawMovePreview(canvas, controls, selected, cell)
                                designer.Refresh()
                            End If
                        End If
                    Case "Drop", "DragCancel"
                        If dragSource >= 0 Then
                            Dim destination = -1
                            If event.Kind = "Drop" Then
                                destination = CanvasCell(event)
                            End If
                            selected = MoveControl(designer, controls, dragSource, destination, selected)
                            nextCell = selected
                            dragSource = -1
                            dragDestination = -1
                            DrawDesign(canvas, controls, selected)
                            designer.Refresh()
                        End If
                End Select
            End If
            If nextCell <> selected Then
                selected = nextCell
                SelectCell(designer, controls, selected)
                DrawDesign(canvas, controls, selected)
                designer.Refresh()
            End If
            If event.Kind = "Click" And event.Name <> "design" Then
                Try
                    If event.Name = "apply" Then
                        ApplyControl(designer, controls, selected)
                        dragSource = -1
                        dragDestination = -1
                        DrawDesign(canvas, controls, selected)
                    End If
                    If event.Name = "delete" Then
                        controls[selected] = Nothing
                        dragSource = -1
                        dragDestination = -1
                        SelectCell(designer, controls, selected)
                        DrawDesign(canvas, controls, selected)
                    End If
                    If event.Name = "open" Then
                        Dim path = designer.ShowDialog("OpenFile", "Open UI XML", layoutPath)
                        If path <> "" Then
                            Dim layout = LoadLayout(path)
                            Dim changed = LayoutXml(controls, designer.Find("title").Text) <> savedXml Or HasPendingControl(designer, controls[selected], selected)
                            If Not changed Or designer.ShowDialog("Confirm", "Discard unsaved changes?", "Opening a layout will replace your current edits.") = "Yes" Then
                                controls = layout.Controls
                                designer.Find("title").Text = layout.Title
                                layoutPath = path
                                savedXml = LayoutXml(controls, layout.Title)
                                selected = 0
                                dragSource = -1
                                dragDestination = -1
                                SelectCell(designer, controls, selected)
                                DrawDesign(canvas, controls, selected)
                                designer.Find("status").Text = "Opened " & path
                            End If
                        End If
                    End If
                    If event.Name = "save" Then
                        Dim xml = LayoutXml(controls, designer.Find("title").Text)
                        Dim path = SaveLayout(designer, xml, layoutPath)
                        If path <> "" Then
                            layoutPath = path
                            savedXml = xml
                            If designer.Find("exportBasic").Checked Then
                                SaveSkeleton(designer, path, controls)
                            End If
                        End If
                    End If
                Catch problem
                    designer.Find("status").Text = problem.Message
                End Try
                designer.Refresh()
            End If
        End If
    End While
Finally
    designer.Close()
End Try
