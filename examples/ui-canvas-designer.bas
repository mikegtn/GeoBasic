' Run geobasic run examples/ui-canvas-designer.bas [layout.xml].
' Use the native outline and labelled controls to edit the layout by keyboard.
' Run with --self-test to check editing, layout markup and export without a display.
Import "ui-designer-document.bas"
Import Xml

Class OutlineEntry
    Public Item As Xml.Node
    Public Depth As Integer

    Public Sub New(item As Xml.Node, depth As Integer)
        Me.Item = item
        Me.Depth = depth
    End Sub
End Class

Sub CollectOutline(node As Xml.Node, depth As Integer, entries As List(Of OutlineEntry))
    entries.Add(New OutlineEntry(node, depth))
    For Each child In node.Children
        CollectOutline(child, depth + 1, entries)
    Next child
End Sub

Function Outline(root As Xml.Node) As List(Of OutlineEntry)
    Dim entries = New List(Of OutlineEntry)()
    CollectOutline(root, 0, entries)
    Return entries
End Function

Function Button(name As String, title As String, width As Integer) As String
    Return "<Button Name=""" & name & """ Text=""" & title & """ Width=""" & ToStr(width) & """/>"
End Function

Function EditorXml() As String
    Dim xml = "<Window Title=""GeoBasic Canvas Designer"" Width=""1040"" Height=""730"" Responsive=""True"" TrackResize=""True"">"
    xml &= "<StackPanel Spacing=""8"">"
    xml &= "<StackPanel Name=""fileBar"" Orientation=""Horizontal"" Wrap=""True"" Spacing=""6"">"
    xml &= Button("new", "New layout", 105) & Button("demo", "Sample layout", 115) & Button("open", "Open XML", 100)
    xml &= Button("save", "Save XML", 100) & Button("saveAs", "Save XML as", 110) & Button("export", "Export BASIC", 115)
    xml &= Button("preview", "Preview layout", 125) & Button("undo", "Undo", 75) & Button("redo", "Redo", 75)
    xml &= "</StackPanel>"
    xml &= "<Grid Spacing=""12"" Height=""405"">"
    xml &= "<StackPanel Row=""0"" Column=""0"" Width=""355"" Spacing=""6"">"
    xml &= "<Label Text=""Layout outline""/><ListBox Name=""outline"" Height=""284""/>"
    xml &= "<StackPanel Orientation=""Horizontal"" Wrap=""True"" Spacing=""6"">"
    xml &= Button("up", "Move up", 90) & Button("down", "Move down", 95) & Button("remove", "Delete", 80)
    xml &= "</StackPanel>"
    xml &= "</StackPanel>"
    xml &= "<StackPanel Row=""0"" Column=""1"" Width=""560"" Spacing=""6"">"
    xml &= "<Label Text=""Control palette""/><ComboBox Name=""kind""/>"
    xml &= "<StackPanel Orientation=""Horizontal"" Wrap=""True"" Spacing=""6"">"
    xml &= Button("addChild", "Add child", 110) & Button("addSibling", "Add beside", 115)
    xml &= "</StackPanel>"
    xml &= "<Label Text=""Destination parent""/><ComboBox Name=""parents""/>"
    xml &= "<StackPanel Orientation=""Horizontal"" Wrap=""True"" Spacing=""6"">"
    xml &= Button("reparent", "Move to parent", 130)
    xml &= "</StackPanel>"
    xml &= "<Label Text=""Property""/><ComboBox Name=""properties""/>"
    xml &= "<Label Name=""valueLabel"" Text=""Property value""/><TextBox Name=""value""/><ComboBox Name=""valueChoice"" Visible=""False""/>"
    xml &= "<StackPanel Orientation=""Horizontal"" Wrap=""True"" Spacing=""6"">"
    xml &= Button("apply", "Apply property", 130) & Button("unset", "Use default", 110)
    xml &= "</StackPanel></StackPanel></Grid>"
    xml &= "<StackPanel Orientation=""Horizontal"" Wrap=""True"" Spacing=""8"">"
    xml &= "<CheckBox Name=""overviewOn"" Text=""Show canvas outline"" Checked=""True"" Width=""195""/>"
    xml &= "<Label Name=""windowSize"" Width=""325"" Text=""Resize the window to see its client size.""/>"
    xml &= "</StackPanel>"
    xml &= "<Canvas Name=""overview"" Height=""148"" TrackInput=""True""/>"
    xml &= "<Label Name=""status"" Text=""Select a parent in the outline, choose a control and use Add child."" Width=""910""/>"
    Return xml & "</StackPanel></Window>"
End Function

Function ExampleLayout() As Xml.Node
    Dim xml = "<Window Title=""Station enquiry"" Width=""715"" Height=""495"" Responsive=""True"" TrackResize=""True"">"
    xml &= "<MenuBar><Menu Text=""File""><MenuItem Name=""close"" Text=""Close preview""/></Menu></MenuBar>"
    xml &= "<StackPanel Spacing=""8""><StackPanel Name=""tools"" Orientation=""Horizontal"" Wrap=""True"" Spacing=""6"">"
    xml &= "<Button Name=""search"" Text=""Find a station"" Width=""160""/>"
    xml &= "<Button Name=""departures"" Text=""Show departures"" Width=""170""/>"
    xml &= "<Button Name=""arrivals"" Text=""Show arrivals"" Width=""145""/>"
    xml &= "<CheckBox Name=""express"" Text=""Express only"" Width=""145""/>"
    xml &= "</StackPanel><Grid Spacing=""7""><Label Text=""Station"" Row=""0"" Column=""0""/>"
    xml &= "<TextBox Name=""station"" Text=""Bath Spa"" Row=""0"" Column=""1""/>"
    xml &= "<ListBox Name=""routes"" Width=""165"" Height=""120"" Row=""1"" Column=""0""/>"
    xml &= "<DataGrid Name=""times"" Columns=""Station|Platform"" Width=""400"" Height=""120"" Row=""1"" Column=""1""/>"
    xml &= "<ComboBox Name=""direction"" Items=""Towards Bristol|Towards London"" Row=""2"" Column=""0""/>"
    xml &= "<Canvas Name=""map"" Width=""320"" Height=""100"" Row=""2"" Column=""1""/></Grid>"
    Return UiDesignerDocument.ReadMarkup(xml & "</StackPanel></Window>")
End Function

Class PreviewRow
    Public Station As String
    Public Platform As Integer

    Public Sub New(station As String, platform As Integer)
        Me.Station = station
        Me.Platform = platform
    End Sub
End Class

Class PreviewModel
    Public Rows As List(Of PreviewRow)
    Public Choices As String[]
    Public Selection As Integer

    Public Sub New()
        Me.Rows = New List(Of PreviewRow)()
        Me.Rows.Add(New PreviewRow("Bath Spa", 2))
        Me.Rows.Add(New PreviewRow("Bristol Temple Meads", 5))
        Me.Choices = Split("Main line|Severn Beach|Weston-super-Mare", "|")
        Me.Selection = -1
    End Sub
End Class

Sub PreparePreview(element As UIElement, model As PreviewModel)
    Select Case element.Kind
        Case "Canvas"
            Dim picture = New UICanvas(420, 140)
            picture.Clear("#E6EEF4")
            picture.DrawLine(35, 86, 385, 53, "#224864", 4)
            picture.DrawEllipse(64, 72, 20, 20, "#276655", True)
            picture.DrawEllipse(323, 48, 20, 20, "#276655", True)
            picture.DrawText("Canvas preview", 22, 30, 21, "#172D44")
            element.Canvas = picture
        Case "ListBox", "ComboBox"
            If element.Items.Length = 0 Then
                element.Bind(model, "Choices", "Items")
                element.Bind(model, "Selection", "SelectedIndex", True)
            End If
        Case "DataGrid"
            Dim columns = element.Columns
            If columns.Length = 2 And columns[0] = "Station" And columns[1] = "Platform" Then
                element.BindRows(model, "Rows")
            ElseIf columns.Length > 0 Then
                Dim values = New String[columns.Length]
                For index As Integer = 0 To columns.Length - 1
                    values[index] = "Sample " & ToStr(index + 1)
                Next index
                element.Data = CsvCreate(columns.Length).CsvAppendRow(values)
            End If
    End Select
    For Each child In element.Children
        PreparePreview(child, model)
    Next child
End Sub

Function OpenPreview(root As Xml.Node, backend As String) As UIWindow
    Dim preview = New UIWindow("Layout preview", backend)
    Try
        preview.LoadXml(UiDesignerDocument.Markup(root))
        preview.TrackResize = True
        preview.Title = "Preview - " & preview.Title
        PreparePreview(preview.Root, New PreviewModel())
        preview.Show()
        Return preview
    Catch problem As Exception
        preview.Close()
        Throw problem
    End Try
End Function

Function BasicString(value As String) As String
    Dim quote = CharFromCode(34)
    Dim escaped = Replace(value, quote, quote & quote)
    ' Express line endings as character codes so the generated source stays valid.
    escaped = Replace(escaped, CharFromCode(13), quote & " & CharFromCode(13) & " & quote)
    escaped = Replace(escaped, CharFromCode(10), quote & " & CharFromCode(10) & " & quote)
    Return quote & escaped & quote
End Function

Function EventGuard(control As Xml.Node, parenthesised As Boolean) As String
    Dim kind = "Change"
    Select Case control.Name
        Case "Button", "MenuItem", "Canvas"
            kind = "Click"
        Case "Window"
            Return "If event.Kind = ""Resize"" Then"
    End Select
    Dim name = BasicString(control.Attribute("Name").ValueOr(""))
    If parenthesised Then
        name = "(" & name & ")"
    End If
    Return "If event.Kind = " & BasicString(kind) & " And event.Name = " & name & " Then"
End Function

Function HasEvent(control As Xml.Node) As Boolean
    If control.Name = "Window" Then
        Return LCase(control.Attribute("TrackResize").ValueOr("False")) = "true"
    End If
    Return control.Attribute("Name").ValueOr("") <> "" And InStr("|Button|MenuItem|Canvas|CheckBox|ListBox|ComboBox|DataGrid|TextBox|", "|" & control.Name & "|") > 0
End Function

Function EventStub(control As Xml.Node, newline As String) As String
    Dim note = "Use event.Text to handle the new text."
    Select Case control.Name
        Case "Button", "MenuItem"
            note = "Handle the click."
        Case "Canvas"
            note = "Use event.X and event.Y for the raster position."
        Case "CheckBox"
            note = "Use event.Checked to handle the new check box state."
        Case "ListBox", "ComboBox", "DataGrid"
            note = "Use event.SelectedIndex to handle the new selection."
        Case "Window"
            note = "Use event.ClientWidth and event.ClientHeight for the actual client size."
    End Select
    Return "    " & EventGuard(control, True) & newline & "        ' TODO: " & note & newline & "    End If" & newline & newline
End Function

Function StubMarker() As String
    Return "' GeoBasic designer inserts new event stubs here."
End Function

Function SkeletonSource(layoutName As String, controls As List(Of OutlineEntry)) As String
    Dim newline = CharFromCode(10)
    Dim source = "' Keep the XML beside this program and run GeoBasic from that folder." & newline & newline
    source = source & "Sub HandleEvent(window As UIWindow, event As UIEvent)" & newline
    source = source & "    If event = Nothing Then" & newline
    source = source & "        Return" & newline
    source = source & "    End If" & newline & newline
    For Each entry In controls
        Dim control = entry.Item
        If HasEvent(control) Then
            source = source & EventStub(control, newline)
        End If
    Next entry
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

Function MergeSkeletonSource(source As String, controls As List(Of OutlineEntry)) As String?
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
    For Each entry In controls
        Dim control = entry.Item
        If HasEvent(control) Then
            If Not headers.Contains(EventLineKey(EventGuard(control, True))) And Not headers.Contains(EventLineKey(EventGuard(control, False))) Then
                stubs = stubs & EventStub(control, newline)
            End If
        End If
    Next entry
    If stubs = "" Then
        Return source
    End If
    If markerAt = 0 Then
        stubs = stubs & "    " & StubMarker() & newline & newline
    End If
    ' Insert between existing lines without reformatting any of the user's source.
    Return Left(source, insertAt - 1) & stubs & Mid(source, insertAt, Len(source))
End Function

Sub SaveSkeleton(window As UIWindow, xmlPath As String, controls As List(Of OutlineEntry))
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
            UiDesignerDocument.WriteAtomic(basicPath, BinaryUtf8(ToStr(updated)))
            status.Text = "Saved XML and added new BASIC event stubs."
            Return
        End If

        ' Keep the generated program portable.
        Dim skeleton = BinaryUtf8(SkeletonSource(FileName(xmlPath), controls))
        UiDesignerDocument.WriteAtomic(basicPath, skeleton)
        status.Text = "Saved XML and BASIC skeleton."
    Catch problem
        status.Text = "XML saved. BASIC export failed. " & problem.Message
    End Try
End Sub

Class DesignerSession
    Public Window As UIWindow
    Public Root As Xml.Node
    Private Selected As Xml.Node
    Private Entries As List(Of OutlineEntry)
    Private Parents As List(Of Xml.Node)
    Private History As List(Of String)
    Private ForwardHistory As List(Of String)
    Private Overview As UICanvas
    Private Preview As UIWindow
    Private Backend As String
    Private Path As String
    Private SavedMarkup As String
    Private OriginalFile As BinaryData
    Private CurrentProperty As String
    Private OverviewStart As Integer
    Private DragSource As Xml.Node
    Private DropTarget As Xml.Node
    Private DropPlacement As String
    Private DropProblem As String

    Public Sub New(backend As String)
        Me.Backend = backend
        Me.Window = New UIWindow("GeoBasic Canvas Designer", backend)
        Me.Window.LoadXml(EditorXml())
        Me.Overview = New UICanvas(980, 148)
        Me.Window.Find("overview").Canvas = Me.Overview
        Me.Window.Find("kind").Items = UiDesignerDocument.ControlKinds()
        Me.Window.Find("kind").SelectedIndex = 1
        Me.ResetDocument(UiDesignerDocument.NewLayout(), "", Nothing)
    End Sub

    Public Sub ResetDocument(root As Xml.Node, path As String, original As BinaryData)
        Me.Root = root
        Me.Selected = root
        Me.Path = path
        Me.SavedMarkup = UiDesignerDocument.Markup(root)
        Me.OriginalFile = original
        Me.History = New List(Of String)()
        Me.ForwardHistory = New List(Of String)()
        Me.CurrentProperty = ""
        Me.ClearDrag()
        Me.DrawOutline()
    End Sub

    Private Sub Status(message As String)
        Me.Window.Find("status").Text = message
    End Sub

    Private Sub Remember(before As String)
        If before = UiDesignerDocument.Markup(Me.Root) Then
            Return
        End If
        Me.History.Add(before)
        If Me.History.Count > 30 Then
            Me.History.RemoveAt(0)
        End If
        Me.ForwardHistory.Clear()
    End Sub

    Public Sub RestoreHistory(back As Boolean)
        Dim fromHistory = Me.History
        Dim toHistory = Me.ForwardHistory
        If Not back Then
            fromHistory = Me.ForwardHistory
            toHistory = Me.History
        End If
        If fromHistory.Count = 0 Then
            Return
        End If
        Dim name = Me.Selected.Attribute("Name").ValueOr("")
        Dim at = fromHistory.Count - 1
        Dim root = UiDesignerDocument.ReadMarkup(fromHistory[at])
        toHistory.Add(UiDesignerDocument.Markup(Me.Root))
        fromHistory.RemoveAt(at)
        Me.Root = root
        Me.Selected = UiDesignerDocument.Find(root, name)
        If Me.Selected = Nothing Then
            Me.Selected = root
        End If
        Me.DrawOutline()
        If back Then
            Me.Status("Undid the last edit.")
        Else
            Me.Status("Redid the last edit.")
        End If
    End Sub

    Private Sub SelectItem(node As Xml.Node)
        Me.Selected = node
        Me.CurrentProperty = ""
        Me.DrawOutline()
        Me.Status("Selected " & UiDesignerDocument.Caption(node) & ".")
    End Sub

    Private Sub DrawOutline()
        Me.Entries = Outline(Me.Root)
        Dim names = New List(Of String)()
        Dim destinations = New List(Of String)()
        Me.Parents = New List(Of Xml.Node)()
        Dim selectedIndex = 0
        For index As Integer = 0 To Me.Entries.Count - 1
            Dim entry = Me.Entries[index]
            Dim indent = UiDesignerDocument.Indent(entry.Depth)
            Dim description = UiDesignerDocument.Caption(entry.Item)
            If entry.Depth > 0 Then
                description = "- " & description
            End If
            names.Add(indent & description)
            If entry.Item = Me.Selected Then
                selectedIndex = index
            End If
            If Me.Selected.Parent <> Nothing And entry.Item <> Me.Selected.Parent And Not Me.Selected.Contains(entry.Item) And UiDesignerDocument.CanContain(entry.Item, Me.Selected.Name) Then
                Me.Parents.Add(entry.Item)
                destinations.Add(indent & UiDesignerDocument.Caption(entry.Item))
            End If
        Next index

        Dim outline = Me.Window.Find("outline")
        outline.Items = names.ToArray()
        outline.SelectedIndex = selectedIndex
        Dim parents = Me.Window.Find("parents")
        parents.Items = destinations.ToArray()
        parents.SelectedIndex = -1
        Me.Window.Find("reparent").Enabled = Me.Parents.Count > 0
        Me.Window.Find("remove").Enabled = Me.Selected.Parent <> Nothing
        Me.Window.Find("addSibling").Enabled = Me.Selected.Parent <> Nothing
        Dim canMoveUp = False
        Dim canMoveDown = False
        If Me.Selected.Parent <> Nothing Then
            Dim index = Me.Selected.Parent.IndexOfChild(Me.Selected)
            canMoveUp = index > 0
            canMoveDown = index < Me.Selected.Parent.ChildCount - 1
        End If
        Me.Window.Find("up").Enabled = canMoveUp
        Me.Window.Find("down").Enabled = canMoveDown

        Dim properties = Me.Window.Find("properties")
        Dim fields = UiDesignerDocument.EditableProperties(Me.Selected)
        properties.Items = fields
        Dim field = 0
        For index As Integer = 0 To fields.Length - 1
            If fields[index] = Me.CurrentProperty Then
                field = index
            End If
        Next index
        properties.SelectedIndex = field
        Me.CurrentProperty = fields[field]
        Me.ReadProperty()
        Me.DrawOverview(selectedIndex)
    End Sub

    Private Sub ReadProperty()
        Dim key = Me.CurrentProperty
        Dim kind = UiDesignerDocument.PropertyKind(key)
        Dim setting = Me.Selected.Attribute(key).ValueOr("")
        Dim label = key & " (" & LCase(kind) & ")"
        If Not Me.Selected.Attributes.ContainsKey(key) Then
            label &= " uses the default"
        End If
        If kind = "List" Then
            label &= ". Separate entries with |."
        End If
        Me.Window.Find("valueLabel").Text = label
        Me.Window.Find("unset").Enabled = Me.Selected.Attributes.ContainsKey(key)
        Dim choices = Me.Window.Find("valueChoice")
        Dim field = Me.Window.Find("value")
        choices.Visible = kind = "Boolean" Or kind = "Orientation"
        field.Visible = Not choices.Visible
        If choices.Visible Then
            Dim values = Split("Use default|True|False", "|")
            If kind = "Orientation" Then
                values = Split("Use default|Horizontal|Vertical", "|")
            End If
            choices.Items = values
            choices.SelectedIndex = 0
            For index As Integer = 1 To values.Length - 1
                If UCase(setting) = UCase(values[index]) Then
                    choices.SelectedIndex = index
                End If
            Next index
        Else
            field.Text = setting
        End If
    End Sub

    Private Function DraftValue() As String
        Dim choices = Me.Window.Find("valueChoice")
        If choices.Visible Then
            If choices.SelectedIndex <= 0 Then
                Return ""
            End If
            Return choices.SelectedText
        End If
        Return Me.Window.Find("value").Text
    End Function

    Private Function HasDraft() As Boolean
        Dim draft = Me.DraftValue()
        Dim current = Me.Selected.Attribute(Me.CurrentProperty).ValueOr("")
        If Me.Window.Find("valueChoice").Visible Then
            Return LCase(draft) <> LCase(current)
        End If
        Return draft <> current
    End Function

    Public Sub ApplyProperty(unset As Boolean)
        Dim before = UiDesignerDocument.Markup(Me.Root)
        Dim key = Me.CurrentProperty
        Dim present = Me.Selected.Attributes.ContainsKey(key)
        Dim previous = Me.Selected.Attribute(key).ValueOr("")
        Try
            Dim value = Me.DraftValue()
            If unset Or (Me.Window.Find("valueChoice").Visible And value = "") Then
                Me.Selected.Attributes.Remove(key)
            Else
                Me.Selected.Attributes[key] = UiDesignerDocument.NormalisedSetting(key, value)
            End If
            UiDesignerDocument.Validate(UiDesignerDocument.Markup(Me.Root))
        Catch problem As Exception
            If present Then
                Me.Selected.Attributes[key] = previous
            Else
                Me.Selected.Attributes.Remove(key)
            End If
            Throw problem
        End Try
        Me.Remember(before)
        Me.DrawOutline()
        Me.Status("Applied " & key & " to " & UiDesignerDocument.Caption(Me.Selected) & ".")
    End Sub

    Private Sub ApplyDraft()
        If Me.HasDraft() Then
            Me.ApplyProperty(False)
        End If
    End Sub

    Private Function ApplySelectionDraft() As Boolean
        Try
            Me.ApplyDraft()
            Return True
        Catch problem As Exception
            ' Restore the native selections without reloading the draft value.
            For index As Integer = 0 To Me.Entries.Count - 1
                If Me.Entries[index].Item = Me.Selected Then
                    Me.Window.Find("outline").SelectedIndex = index
                    Exit For
                End If
            Next index
            Dim properties = Me.Window.Find("properties")
            Dim fields = properties.Items
            For index As Integer = 0 To fields.Length - 1
                If fields[index] = Me.CurrentProperty Then
                    properties.SelectedIndex = index
                    Exit For
                End If
            Next index
            Me.Status(problem.Message & " Correct the draft before changing selection.")
            Return False
        End Try
    End Function

    Public Sub ChangeOutline(index As Integer)
        If index >= 0 And index < Me.Entries.Count Then
            Dim selected = Me.Entries[index].Item
            If Me.ApplySelectionDraft() Then
                Me.SelectItem(selected)
            End If
        End If
    End Sub

    Public Sub ChangeProperty(nextKey As String)
        If nextKey <> "" And nextKey <> Me.CurrentProperty And Me.ApplySelectionDraft() Then
            Dim properties = Me.Window.Find("properties")
            Dim fields = properties.Items
            For index As Integer = 0 To fields.Length - 1
                If fields[index] = nextKey Then
                    properties.SelectedIndex = index
                    Me.CurrentProperty = nextKey
                    Me.ReadProperty()
                    Exit For
                End If
            Next index
        End If
    End Sub

    Private Function OverviewRows() As Integer
        Return Max(1, (Me.Overview.Height - 10) \ 28)
    End Function

    Private Sub DrawOverview(index As Integer)
        Dim picture = Me.Overview
        Dim rows = Me.OverviewRows()
        Me.OverviewStart = Max(0, Min(index - rows \ 2, Me.Entries.Count - rows))
        picture.Clear("#203448")
        For row As Integer = 0 To rows - 1
            Dim at = Me.OverviewStart + row
            If at >= Me.Entries.Count Then
                Exit For
            End If
            Dim entry = Me.Entries[at]
            Dim y = row * 28 + 4
            Dim x = Min(24 * entry.Depth + 8, picture.Width \ 2)
            Dim fill = "#304A60"
            If at = index Then
                fill = "#135F89"
            End If
            picture.DrawRectangle(x, y, picture.Width - x - 8, 25, fill, True)
            If Me.DragSource <> Nothing And entry.Item = Me.DropTarget Then
                If Me.DropProblem <> "" Then
                    picture.DrawRectangle(x, y, picture.Width - x - 8, 25, "#FF9B8D", False, 3)
                ElseIf Me.DropPlacement = "Inside" Then
                    picture.DrawRectangle(x, y, picture.Width - x - 8, 25, "#83ECC3", False, 3)
                Else
                    Dim marker = y
                    If Me.DropPlacement = "After" Then
                        marker += 25
                    End If
                    picture.DrawLine(x, marker, picture.Width - 8, marker, "#83ECC3", 4)
                End If
            End If
            Dim caption = UiDesignerDocument.Caption(entry.Item)
            Dim limit = Max(5, (picture.Width - x - 28) \ 10)
            If Len(caption) > limit Then
                Dim last = CharCode(Mid(caption, limit, 1))
                If last >= 55296 And last <= 56319 Then
                    limit -= 1
                End If
                caption = Left(caption, limit) & "..."
            End If
            picture.DrawText(caption, x + 9, y + 18, 15, "#FFFFFF")
        Next row
        Me.Window.Refresh()
    End Sub

    Public Sub Resize(event As UIEvent)
        Dim wide = ValueOr(event.ClientWidth, 0)
        Dim tall = ValueOr(event.ClientHeight, 0)
        Me.Window.Find("windowSize").Text = "Actual client size " & ToStr(wide) & " Ã— " & ToStr(tall)
        Dim canvasWidth = Max(220, Min(1600, wide - 28))
        If Me.Overview.Width <> canvasWidth Then
            If Me.DragSource <> Nothing Then
                Me.ClearDrag()
                Me.Status("Drag cancelled because the canvas resized.")
            End If
            Me.Overview.Resize(canvasWidth, Me.Overview.Height, False)
            Me.DrawOverview(Me.Window.Find("outline").SelectedIndex)
        End If
    End Sub

    Private Function CanvasIndex(event As UIEvent) As Integer
        Dim y = ValueOr(event.Y, -1) - 4
        If y < 0 Or y \ 28 >= Me.OverviewRows() Or y Mod 28 >= 25 Then
            Return -1
        End If
        Dim index = Me.OverviewStart + y \ 28
        If index >= Me.Entries.Count Then
            Return -1
        End If
        Return index
    End Function

    Private Sub ClearDrag()
        Me.DragSource = Nothing
        Me.DropTarget = Nothing
        Me.DropPlacement = ""
        Me.DropProblem = ""
    End Sub

    Private Sub CancelDrag()
        If Me.DragSource = Nothing Then
            Return
        End If
        Me.ClearDrag()
        Me.DrawOverview(Me.Window.Find("outline").SelectedIndex)
        Me.Status("Drag cancelled.")
    End Sub

    Private Function DropZone(target As Xml.Node, event As UIEvent) As String
        Dim y = (ValueOr(event.Y, 4) - 4) Mod 28
        If target.Name = "Window" Or UiDesignerDocument.IsLayout(target.Name) Or target.Name = "Menu" Or target.Name = "MenuBar" Then
            If y >= 7 And y < 18 Then
                Return "Inside"
            End If
        End If
        If y < 13 Then
            Return "Before"
        End If
        Return "After"
    End Function

    Private Sub PointAtDrop(event As UIEvent, index As Integer)
        Dim target As Xml.Node
        Dim placement = ""
        If index >= 0 Then
            target = Me.Entries[index].Item
            placement = Me.DropZone(target, event)
        End If
        If target = Me.DropTarget And placement = Me.DropPlacement Then
            Return
        End If
        Me.DropTarget = target
        Me.DropPlacement = placement
        Me.DropProblem = UiDesignerDocument.DropProblem(Me.DragSource, target, placement)
        If Me.DropProblem = "" Then
            Me.Status("Move " & UiDesignerDocument.Caption(Me.DragSource) & " " & LCase(placement) & " " & UiDesignerDocument.Caption(target) & ".")
        Else
            Me.Status(Me.DropProblem)
        End If
        Me.DrawOverview(Me.Window.Find("outline").SelectedIndex)
    End Sub

    Private Sub FinishDrop(event As UIEvent, index As Integer)
        Dim source = Me.DragSource
        If source = Nothing Then
            Return
        End If
        Dim target As Xml.Node
        Dim placement = ""
        If index >= 0 Then
            target = Me.Entries[index].Item
            placement = Me.DropZone(target, event)
        End If
        Me.ClearDrag()
        Me.DrawOverview(Me.Window.Find("outline").SelectedIndex)
        Dim problem = UiDesignerDocument.DropProblem(source, target, placement)
        If problem <> "" Then
            Me.Status(problem)
            Return
        End If
        Me.ApplyDraft()
        Dim before = UiDesignerDocument.Markup(Me.Root)
        UiDesignerDocument.Drop(source, target, placement)
        Me.CompleteStructure(before, source)
    End Sub

    Private Sub CanvasEvent(event As UIEvent)
        Dim index = Me.CanvasIndex(event)
        Select Case event.Kind
            Case "Click"
                If index >= 0 Then
                    Dim selected = Me.Entries[index].Item
                    Me.ApplyDraft()
                    Me.SelectItem(selected)
                End If
            Case "Hover"
                If index >= 0 Then
                    Me.Window.ShowTooltip(event, UiDesignerDocument.Caption(Me.Entries[index].Item))
                End If
            Case "KeyDown"
                If event.Key = "Escape" Then
                    Me.CancelDrag()
                    Return
                End If
                If Me.DragSource <> Nothing Then
                    Return
                End If
                Dim at = Me.Window.Find("outline").SelectedIndex
                Dim nextIndex = at
                If event.Key = "Up" Then
                    nextIndex -= 1
                End If
                If event.Key = "Down" Then
                    nextIndex += 1
                End If
                If nextIndex <> at And nextIndex >= 0 And nextIndex < Me.Entries.Count Then
                    Dim selected = Me.Entries[nextIndex].Item
                    Me.ApplyDraft()
                    Me.SelectItem(selected)
                End If
            Case "DragStart"
                Me.ClearDrag()
                If index >= 0 Then
                    Dim source = Me.Entries[index].Item
                    If source.Parent = Nothing Then
                        Me.Status("The window cannot be dragged.")
                    Else
                        Me.DragSource = source
                        Me.Status("Drop near a sibling's edge to reorder, or in a container's centre to move inside.")
                    End If
                End If
            Case "DragMove"
                If Me.DragSource <> Nothing Then
                    Me.PointAtDrop(event, index)
                End If
            Case "DragCancel"
                Me.CancelDrag()
            Case "Drop"
                Me.FinishDrop(event, index)
        End Select
    End Sub

    Private Sub EditStructure(action As String)
        Dim destination As Xml.Node
        If action = "reparent" Then
            Dim index = Me.Window.Find("parents").SelectedIndex
            If index < 0 Or index >= Me.Parents.Count Then
                Throw "Choose a destination parent from the list first."
            End If
            destination = Me.Parents[index]
        End If
        Me.ApplyDraft()
        Dim before = UiDesignerDocument.Markup(Me.Root)
        Dim nextSelection = Me.Selected
        Select Case action
            Case "addChild"
                nextSelection = UiDesignerDocument.Add(Me.Root, Me.Selected, Me.Window.Find("kind").SelectedText, Me.Selected.ChildCount)
            Case "addSibling"
                Dim parent = Me.Selected.Parent
                If parent = Nothing Then
                    Throw "Select an element below the window to add a sibling."
                End If
                nextSelection = UiDesignerDocument.Add(Me.Root, parent, Me.Window.Find("kind").SelectedText, parent.IndexOfChild(Me.Selected) + 1)
            Case "up"
                UiDesignerDocument.Move(Me.Selected, -1)
            Case "down"
                UiDesignerDocument.Move(Me.Selected, 1)
            Case "reparent"
                UiDesignerDocument.Reparent(destination, Me.Selected)
            Case "remove"
                nextSelection = Me.Selected.Parent
                UiDesignerDocument.Remove(Me.Selected)
        End Select
        Me.CompleteStructure(before, nextSelection)
    End Sub

    Private Sub CompleteStructure(before As String, nextSelection As Xml.Node)
        Try
            UiDesignerDocument.Validate(UiDesignerDocument.Markup(Me.Root))
        Catch problem As Exception
            Dim index = Me.Window.Find("outline").SelectedIndex
            Me.Root = UiDesignerDocument.ReadMarkup(before)
            Me.SelectItem(Outline(Me.Root)[Max(0, index)].Item)
            Throw problem
        End Try
        Me.Remember(before)
        Me.SelectItem(nextSelection)
    End Sub

    Private Function DiscardAllowed() As Boolean
        If Not Me.HasDraft() And UiDesignerDocument.Markup(Me.Root) = Me.SavedMarkup Then
            Return True
        End If
        Return Me.Window.ShowDialog("Confirm", "Discard unsaved layout changes?", "Choose No to keep editing the current layout.") = "Yes"
    End Function

    Public Sub OpenPath(path As String)
        Dim source = ReadBinary(path)
        Dim root = UiDesignerDocument.LoadLayout(path)
        If Not BinaryEquals(ReadBinary(path), source) Then
            Throw "The XML file changed while it was being read. Open it again."
        End If
        Me.ResetDocument(root, FullPath(path), source)
        Me.Status("Opened " & FileName(path) & ".")
    End Sub

    Public Sub Save(asNew As Boolean)
        Me.ApplyDraft()
        Dim path = Me.Path
        If path = "" Or asNew Then
            Dim initial = path
            If initial = "" Then
                initial = FullPath("designed-ui.xml")
            End If
            path = Me.Window.ShowDialog("SaveFile", "Save GeoBasic UI XML", initial)
            If path = "" Then
                Return
            End If
            If FileExtension(path) = "" Then
                path &= ".xml"
            End If
            path = FullPath(path)
        End If
        Dim xml = UiDesignerDocument.Markup(Me.Root)
        UiDesignerDocument.Validate(xml)
        If Me.Path <> "" And path = Me.Path And Me.OriginalFile <> Nothing Then
            If Not FileExists(path) Or Not BinaryEquals(Me.OriginalFile, ReadBinary(path)) Then
                Throw "The XML file changed on disk. Open it again or use Save XML as."
            End If
        End If
        Dim content = BinaryUtf8(xml)
        If xml = Me.SavedMarkup And Me.OriginalFile <> Nothing Then
            content = Me.OriginalFile
        End If
        UiDesignerDocument.WriteAtomic(path, content)
        Me.OriginalFile = content
        Me.Path = path
        Me.SavedMarkup = xml
        Me.Status("Saved " & FileName(path) & ".")
    End Sub

    Private Sub StartPreview()
        Me.ApplyDraft()
        Dim nextWindow = OpenPreview(Me.Root, Me.Backend)
        If Me.Preview <> Nothing Then
            Me.Preview.Close()
        End If
        Me.Preview = nextWindow
        Me.Status("Preview opened. Resize it to try its layout.")
    End Sub

    Private Sub PollPreview()
        If Me.Preview = Nothing Or Not Me.Preview.IsOpen Then
            Return
        End If
        Dim event = Me.Preview.NextEvent(0)
        If event = Nothing Then
            Return
        End If
        Select Case event.Kind
            Case "Resize"
                Dim width = ValueOr(event.ClientWidth, 0)
                Dim height = ValueOr(event.ClientHeight, 0)
                Me.Status("Preview client size " & ToStr(width) & " Ã— " & ToStr(height))
            Case "Click"
                If event.Name = "close" Then
                    Me.Preview.Close()
                End If
        End Select
    End Sub

    Public Sub Process(event As UIEvent)
        If event.Kind = "Resize" Then
            Me.Resize(event)
            Return
        End If
        If event.Name = "overview" Then
            Me.CanvasEvent(event)
            Return
        End If
        If Me.DragSource <> Nothing And (event.Kind = "Change" Or event.Kind = "Click") Then
            Me.CancelDrag()
        End If
        If event.Kind = "Change" Then
            Select Case event.Name
                Case "outline"
                    Me.ChangeOutline(event.SelectedIndex)
                Case "properties"
                    Me.ChangeProperty(event.Text)
                Case "overviewOn"
                    Me.Window.Find("overview").Visible = event.Checked
            End Select
            Return
        End If
        If event.Kind <> "Click" Then
            Return
        End If
        Select Case event.Name
            Case "apply"
                Me.ApplyProperty(False)
            Case "unset"
                Me.ApplyProperty(True)
            Case "addChild", "addSibling", "up", "down", "remove", "reparent"
                Me.EditStructure(event.Name)
            Case "undo"
                Me.RestoreHistory(True)
            Case "redo"
                Me.RestoreHistory(False)
            Case "preview"
                Me.StartPreview()
            Case "new", "demo"
                If Me.DiscardAllowed() Then
                    Dim root = UiDesignerDocument.NewLayout()
                    If event.Name = "demo" Then
                        root = ExampleLayout()
                    End If
                    Me.ResetDocument(root, "", Nothing)
                    Me.Status("Opened a new layout.")
                End If
            Case "open"
                Dim path = Me.Window.ShowDialog("OpenFile", "Open GeoBasic UI XML", FullPath("designed-ui.xml"))
                If path <> "" And Me.DiscardAllowed() Then
                    Me.OpenPath(path)
                End If
            Case "save", "saveAs"
                Me.Save(event.Name = "saveAs")
            Case "export"
                If Me.Path = "" Or Me.HasDraft() Or UiDesignerDocument.Markup(Me.Root) <> Me.SavedMarkup Then
                    Throw "Save the current XML layout before exporting a BASIC skeleton."
                End If
                SaveSkeleton(Me.Window, Me.Path, Outline(Me.Root))
        End Select
    End Sub

    Public Sub Run()
        Try
            Me.Window.Show()
            While Me.Window.IsOpen
                Dim event = Me.Window.NextEvent(0.08)
                Try
                    If event <> Nothing And Me.Window.IsOpen Then
                        Me.Process(event)
                    End If
                    Me.PollPreview()
                Catch problem As Exception
                    Me.Status(problem.Message)
                End Try
            End While
        Finally
            If Me.Preview <> Nothing Then
                Me.Preview.Close()
            End If
            Me.Window.Close()
        End Try
    End Sub
End Class
Sub RequireDesigner(condition As Boolean, message As String)
    If Not condition Then
        Throw "Designer test failed. " & message
    End If
End Sub

Sub TestOutlineDrop()
    Dim root = UiDesignerDocument.NewLayout()
    Dim first = UiDesignerDocument.Add(root, root, "StackPanel", 0)
    Dim second = UiDesignerDocument.Add(root, root, "Grid", 1)
    Dim one = UiDesignerDocument.Add(root, first, "Button", 0)
    Dim two = UiDesignerDocument.Add(root, first, "Button", 1)
    Dim leaf = UiDesignerDocument.Add(root, second, "Label", 0)
    Dim baseline = UiDesignerDocument.Markup(root)
    RequireDesigner(UiDesignerDocument.DropProblem(two, one, "Before") = "", "Allow dropping before a sibling.")
    RequireDesigner(UiDesignerDocument.DropProblem(one, two, "After") = "", "Allow dropping after a sibling.")
    RequireDesigner(UiDesignerDocument.DropProblem(one, second, "Inside") = "", "Allow dropping into a suitable parent.")
    RequireDesigner(UiDesignerDocument.DropProblem(root, second, "Inside") <> "", "Prevent dragging the window.")
    RequireDesigner(UiDesignerDocument.DropProblem(first, one, "Inside") <> "", "Prevent cyclic drops.")
    RequireDesigner(UiDesignerDocument.DropProblem(one, one, "Inside") <> "", "Reject self drops.")
    RequireDesigner(UiDesignerDocument.DropProblem(one, leaf, "Inside") <> "", "Reject dropping into a leaf.")
    RequireDesigner(UiDesignerDocument.DropProblem(one, leaf, "Before") <> "", "Reject reordering across unlike parents.")
    RequireDesigner(UiDesignerDocument.DropProblem(one, Nothing, "Inside") <> "", "Reject drops beyond the outline.")
    RequireDesigner(UiDesignerDocument.Markup(root) = baseline, "Leave the original tree untouched while previewing a drop.")
    UiDesignerDocument.Drop(two, one, "Before")
    RequireDesigner(first.Children[0] = two, "Reorder by dropping before a sibling.")
    UiDesignerDocument.Drop(two, one, "After")
    RequireDesigner(first.Children[1] = two, "Reorder by dropping after a sibling.")
    UiDesignerDocument.Drop(two, second, "Inside")
    RequireDesigner(second.Children[1] = two And first.ChildCount = 1 And two.Attribute("Row").ValueOr("") = "1", "Reparent using the existing grid placement rules.")
    Dim afterMove = UiDesignerDocument.Markup(root)
    Try
        UiDesignerDocument.Drop(second, two, "Inside")
        Throw "The drop should have been rejected."
    Catch problem As Exception
        RequireDesigner(InStr(problem.Message, "descendant") > 0, "Explain why a cyclic drop was rejected.")
    End Try
    RequireDesigner(UiDesignerDocument.Markup(root) = afterMove, "Preserve the tree after a rejected drop.")
    UiDesignerDocument.Validate(afterMove)
End Sub

Sub TestInvalidSelectionDraft()
    Dim session = New DesignerSession("Headless")
    Dim root = UiDesignerDocument.NewLayout()
    Dim panel = UiDesignerDocument.Add(root, root, "Panel", 0)
    session.ResetDocument(root, "", Nothing)
    Try
        Dim outline = session.Window.Find("outline")
        Dim properties = session.Window.Find("properties")
        Dim field = session.Window.Find("value")
        properties.SelectedIndex = 1
        session.ChangeProperty(properties.SelectedText)
        field.Text = "invalid width"

        outline.SelectedIndex = 1
        session.ChangeOutline(outline.SelectedIndex)
        RequireDesigner(outline.SelectedIndex = 0, "Keep the outline on the control with the invalid draft.")

        properties.SelectedIndex = 2
        session.ChangeProperty(properties.SelectedText)
        RequireDesigner(properties.SelectedText = "Width" And field.Text = "invalid width", "Keep the original property and its draft editable.")
        RequireDesigner(InStr(session.Window.Find("status").Text, "Width needs a whole number") > 0, "Explain why the selection stayed on Width.")

        field.Text = "900"
        outline.SelectedIndex = 1
        session.ChangeOutline(outline.SelectedIndex)
        RequireDesigner(root.Attribute("Width").ValueOr("") = "900" And panel.Attribute("Width").ValueOr("") = "", "Apply the corrected draft to the original control.")
        RequireDesigner(outline.SelectedIndex = 1 And properties.SelectedText = "Name", "Select the new control after applying the corrected draft.")
    Finally
        session.Window.Close()
    End Try
End Sub

Sub TestLayoutFile(original As String)
    Dim session = New DesignerSession("Headless")
    Dim path = CreateTempFile()
    Try
        WriteText(path, original)
        Dim bytes = ReadBinary(path)
        session.OpenPath(path)
        session.Save(False)
        RequireDesigner(BinaryEquals(bytes, ReadBinary(path)), "Keep the original bytes when a layout has not changed.")

        Dim button = UiDesignerDocument.Find(session.Root, "legacy")
        button.Attributes["Text"] = "Arrivals & departures"
        session.Save(False)
        session.OpenPath(path)
        Dim grid = Xml.Find(session.Root, "Grid")
        RequireDesigner(Xml.Find(grid, "Button").Attribute("Text") = "Arrivals & departures", "Reopen the edited XML from disk.")

        Dim opened = session.Root
        WriteText(path, "<Window><Unknown/></Window>")
        Try
            session.OpenPath(path)
            Throw "An invalid control was accepted."
        Catch invalidLayout As Exception
            RequireDesigner(InStr(invalidLayout.Message, "Unknown") > 0 And session.Root = opened, "Keep the current layout if Open fails.")
        End Try
        Try
            session.Save(False)
            Throw "Save overwrote another editor's changes."
        Catch externalEdit As Exception
            RequireDesigner(InStr(externalEdit.Message, "changed on disk") > 0, "Protect changes made outside the Designer.")
        End Try
        RequireDesigner(ReadText(path) = "<Window><Unknown/></Window>", "Leave the external changes intact.")
    Finally
        session.Window.Close()
        DeleteFile(path)
    End Try
End Sub

Sub SelfTest()
    TestOutlineDrop()
    TestInvalidSelectionDraft()
    Dim xml = "<?xml version=""1.0""?><!-- retained if saved without edits --><Window Title=""Legacy &amp; Co"" Width=""680"" Height=""340""><Grid Width=""640"" Height=""288"" Spacing=""0""><Label Row=""0"" Column=""0"" Width=""160"" Height=""48"" /><Button Name=""legacy"" Text=""Open &#x1F686;"" Row=""0"" Column=""1"" Width=""160"" Height=""48"" /></Grid></Window>"
    TestLayoutFile(xml)
    Dim legacy = UiDesignerDocument.ReadMarkup(xml)
    RequireDesigner(legacy.Attribute("Title").ValueOr("") = "Legacy & Co", "Read a legacy title with XML entities.")
    Dim oldGrid = legacy.Children[0]
    RequireDesigner(oldGrid.ChildCount = 2 And oldGrid.Children[0].Attribute("Name").ValueOr("") = "", "Keep the legacy blank grid cell.")
    Dim priorButton = UiDesignerDocument.Find(legacy, "legacy")
    RequireDesigner(priorButton.Attribute("Text").ValueOr("") = "Open 🚆" And priorButton.Attribute("Column").ValueOr("") = "1", "Read legacy text and coordinates.")
    Dim legacyRoundTrip = UiDesignerDocument.ReadMarkup(UiDesignerDocument.Markup(legacy))
    RequireDesigner(UiDesignerDocument.Markup(legacyRoundTrip) = UiDesignerDocument.Markup(legacy), "Round-trip the legacy design.")

    Dim root = UiDesignerDocument.NewLayout()
    Dim panel = UiDesignerDocument.Add(root, root, "StackPanel", 0)
    panel.Attributes["Orientation"] = "Horizontal"
    panel.Attributes["Wrap"] = "True"
    Dim grid = UiDesignerDocument.Add(root, root, "Grid", 1)
    grid.Attributes["Responsive"] = "False"
    Dim text = UiDesignerDocument.Add(root, panel, "TextBox", 0)
    Dim button = UiDesignerDocument.Add(root, panel, "Button", 1)
    Dim originalName = button.Attribute("Name").ValueOr("")
    UiDesignerDocument.Move(button, -1)
    RequireDesigner(panel.Children[0] = button, "Reorder siblings.")
    UiDesignerDocument.Reparent(grid, button)
    RequireDesigner(grid.ChildCount = 1 And panel.ChildCount = 1 And button.Attribute("Row").ValueOr("") = "0", "Move a control into a grid.")
    UiDesignerDocument.Remove(text)
    RequireDesigner(panel.ChildCount = 0, "Remove a selected child.")
    Try
        UiDesignerDocument.Attach(panel, root, 0)
        Throw "The move should not have succeeded."
    Catch problem As Exception
        RequireDesigner(InStr(problem.Message, "ancestors") > 0, "Diagnose a cyclic move.")
    End Try
    Dim copy = UiDesignerDocument.ReadMarkup(UiDesignerDocument.Markup(root))
    RequireDesigner(Not copy.Children[0].Attributes.ContainsKey("Responsive"), "Preserve inherited Responsive.")
    RequireDesigner(copy.Children[1].Attribute("Responsive").ValueOr("") = "False", "Preserve an explicit Responsive override.")
    RequireDesigner(UiDesignerDocument.Find(copy, originalName).Parent.Name = "Grid", "Keep a moved control in its new parent.")
    Try
        UiDesignerDocument.ReadMarkup("<Window><Grid Wrap=""True""/></Window>")
        Throw "Unsupported markup should not have loaded."
    Catch problem As Exception
        RequireDesigner(InStr(problem.Message, "Wrap") > 0, "Surface the native XML validator's error.")
    End Try

    Dim session = New DesignerSession("Headless")
    Dim preview = OpenPreview(ExampleLayout(), "Headless")
    Try
        RequireDesigner(session.Window.TrackResize And session.Window.Find("fileBar").Wrap, "Use wrapping and resize events in the editor.")
        session.Window.Find("value").Text = "Edited title"
        session.ApplyProperty(False)
        RequireDesigner(session.Root.Attribute("Title").ValueOr("") = "Edited title", "Apply the typed inspector's property.")
        session.RestoreHistory(True)
        RequireDesigner(session.Root.Attribute("Title").ValueOr("") = "Designed UI", "Undo the inspector edit.")
        session.RestoreHistory(False)
        RequireDesigner(session.Root.Attribute("Title").ValueOr("") = "Edited title", "Redo the inspector edit.")
        RequireDesigner(preview.TrackResize And preview.Find("tools").Wrap, "Use wrapping and resize events in the preview.")
        RequireDesigner(CsvRows(preview.Find("times").Data) = 2 And preview.Find("routes").Items.Length = 3, "Bind typed preview data.")
        RequireDesigner(preview.Find("map").Canvas <> Nothing, "Draw into a sample canvas.")
    Finally
        preview.Close()
        session.Window.Close()
    End Try

    Dim fixture = ExampleLayout()
    Dim skeleton = SkeletonSource("layout.xml", Outline(fixture))
    Dim directory = CreateTempDirectory()
    Dim script = JoinPath(directory, "layout.bas")
    Try
        UiDesignerDocument.WriteAtomic(script, BinaryUtf8(skeleton))
        CheckFile(script)
        Dim previous = UiDesignerDocument.NewLayout()
        UiDesignerDocument.Add(previous, previous, "Button", 0)
        Dim oldSkeleton = SkeletonSource("layout.xml", Outline(previous))
        oldSkeleton = Replace(oldSkeleton, "' TODO: Handle the click.", "Print ""existing handler""")
        Dim crlf = CharFromCode(13) & CharFromCode(10)
        Dim bom = CharFromCode(65279)
        oldSkeleton = bom & Replace(oldSkeleton, CharFromCode(10), crlf)
        Dim newButton = UiDesignerDocument.Add(previous, previous, "Button", 1)
        Dim merged = MergeSkeletonSource(oldSkeleton, Outline(previous)).ValueOr("")
        RequireDesigner(Left(merged, 1) = bom And InStr(merged, "Print ""existing handler""" & crlf) > 0, "Preserve the user's existing handler, UTF-8 marker and newlines.")
        RequireDesigner(InStr(merged, newButton.Attribute("Name").ValueOr("")) > 0, "Insert the new event handler.")
        RequireDesigner(MergeSkeletonSource(merged, Outline(previous)) = merged, "Repeat export without duplicating handlers.")
        RequireDesigner(MergeSkeletonSource("Print 1", Outline(previous)) = Nothing, "Leave unrelated BASIC source intact.")
        UiDesignerDocument.WriteAtomic(script, BinaryUtf8(merged))
        CheckFile(script)
    Finally
        If FileExists(script) Then
            DeleteFile(script)
        End If
        DeleteDirectory(directory)
    End Try
    Print "PASS designer markup, editing, preview bindings and BASIC export"
End Sub

Function AwaitResize(window As UIWindow) As UIEvent
    For attempt As Integer = 1 To 20
        Dim event = window.NextEvent(0.1)
        If event <> Nothing And event.Kind = "Resize" Then
            Return event
        End If
    Next attempt
    Throw "The Win32 window did not report its new client size."
End Function

Sub WindowsTest()
    Dim session = New DesignerSession("Windows")
    Dim preview As UIWindow
    Try
        session.Window.Show()
        session.Window.Width = 865
        session.Window.Height = 670
        Dim editorSize = AwaitResize(session.Window)
        session.Process(editorSize)
        RequireDesigner(ValueOr(editorSize.ClientWidth, 0) > 0 And ValueOr(editorSize.ClientHeight, 0) > 0, "Read the native editor client size.")
        RequireDesigner(InStr(session.Window.Find("windowSize").Text, ToStr(editorSize.ClientWidth)) > 0, "Update the editor from the actual resize event.")
        preview = OpenPreview(ExampleLayout(), "Windows")
        preview.Width = 465
        Dim previewSize = AwaitResize(preview)
        RequireDesigner(ValueOr(previewSize.ClientWidth, 0) > 0 And ValueOr(previewSize.ClientWidth, 0) < 715, "Read the narrower native preview size.")
    Finally
        If preview <> Nothing Then
            preview.Close()
        End If
        session.Window.Close()
    End Try
    Print "PASS Win32 designer and preview resized"
End Sub

Dim arguments = Arguments()
If arguments.Length > 0 And arguments[0] = "--self-test" Then
    SelfTest()
ElseIf arguments.Length > 0 And arguments[0] = "--windows-test" Then
    WindowsTest()
Else
    Dim designer = New DesignerSession("Native")
    If arguments.Length > 0 Then
        designer.OpenPath(arguments[0])
    End If
    designer.Run()
End If
