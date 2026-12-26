' Editable GeoBasic UI markup, shared by the designer and its offline checks.
Module UiDesignerDocument
    Class Node
        Public Kind As String
        Public Parent As Node
        Public Children As List(Of Node)
        Public Attributes As Dictionary(Of String,String)

        Public Sub New(kind As String)
            Me.Kind = kind
            Me.Children = New List(Of Node)()
            Me.Attributes = New Dictionary(Of String,String)()
        End Sub

        Public Function Setting(key As String, fallback As String) As String
            If Me.Attributes.ContainsKey(key) Then
                Return Me.Attributes[key]
            End If
            Return fallback
        End Function

        Public Function Caption() As String
            Dim name = Me.Setting("Name", "")
            If Me.Kind = "Window" Then
                Return "Window  " & Me.Setting("Title", "Untitled")
            End If
            If name = "" Then
                Return Me.Kind & " (unnamed)"
            End If
            Return Me.Kind & "  " & name
        End Function
    End Class

    Function ControlKinds() As String[]
        Return Split("Panel|StackPanel|Grid|Label|TextBox|Button|CheckBox|ListBox|ComboBox|DataGrid|Canvas|MenuBar|Menu|MenuItem|Separator", "|")
    End Function

    Function IsStack(kind As String) As Boolean
        Return kind = "Panel" Or kind = "StackPanel"
    End Function

    Function IsLayout(kind As String) As Boolean
        Return IsStack(kind) Or kind = "Grid"
    End Function

    Function CanContain(parent As Node, childKind As String) As Boolean
        Select Case parent.Kind
            Case "Window"
                If childKind = "MenuBar" Then
                    For Each node In parent.Children
                        If node.Kind = "MenuBar" Then
                            Return False
                        End If
                    Next node
                    Return True
                End If
                Return childKind <> "Window" And childKind <> "Menu" And childKind <> "MenuItem" And childKind <> "Separator"
            Case "Panel", "StackPanel", "Grid"
                Return childKind <> "Window" And childKind <> "MenuBar" And childKind <> "Menu" And childKind <> "MenuItem" And childKind <> "Separator"
            Case "MenuBar"
                Return childKind = "Menu"
            Case "Menu"
                Return childKind = "Menu" Or childKind = "MenuItem" Or childKind = "Separator"
        End Select
        Return False
    End Function

    Function ContainsNode(root As Node, target As Node) As Boolean
        Dim at = target
        While at <> Nothing
            If at = root Then
                Return True
            End If
            at = at.Parent
        End While
        Return False
    End Function

    Function IndexOfChild(parent As Node, child As Node) As Integer
        For index As Integer = 0 To parent.Children.Count - 1
            If parent.Children[index] = child Then
                Return index
            End If
        Next index
        Throw "The selected element is no longer in its parent."
    End Function

    Sub Attach(parent As Node, child As Node, index As Integer)
        If child.Parent = parent Then
            Return
        End If
        If ContainsNode(child, parent) Then
            Throw "An element cannot contain itself or one of its ancestors."
        End If
        If Not CanContain(parent, child.Kind) Then
            Throw parent.Kind & " cannot contain " & child.Kind & "."
        End If
        If child.Parent <> Nothing Then
            Dim previous = child.Parent
            previous.Children.RemoveAt(IndexOfChild(previous, child))
        End If
        parent.Children.Insert(index, child)
        child.Parent = parent
    End Sub

    Sub Reparent(parent As Node, child As Node)
        Attach(parent, child, parent.Children.Count)
        child.Attributes.Remove("Row")
        child.Attributes.Remove("Column")
        child.Attributes.Remove("RowSpan")
        child.Attributes.Remove("ColumnSpan")
        If parent.Kind = "Grid" Then
            Dim row = 0
            For Each sibling In parent.Children
                If sibling <> child Then
                    row = Max(row, ToInt(sibling.Setting("Row", "0")) + ToInt(sibling.Setting("RowSpan", "1")))
                End If
            Next sibling
            child.Attributes["Row"] = ToStr(row)
        End If
    End Sub

    Sub Remove(node As Node)
        If node.Parent = Nothing Then
            Throw "The window cannot be removed."
        End If
        node.Parent.Children.RemoveAt(IndexOfChild(node.Parent, node))
        node.Parent = Nothing
    End Sub

    Sub Move(node As Node, direction As Integer)
        Dim parent = node.Parent
        If parent = Nothing Then
            Throw "The window cannot be moved."
        End If
        Dim index = IndexOfChild(parent, node)
        Dim destination = index + direction
        If destination < 0 Or destination >= parent.Children.Count Then
            Throw "The selected element is already at that end of its parent."
        End If
        parent.Children.RemoveAt(index)
        parent.Children.Insert(destination, node)
    End Sub

    Function DropShift(source As Node, target As Node, placement As String) As Integer
        Dim previous = IndexOfChild(source.Parent, source)
        Dim destination = IndexOfChild(source.Parent, target)
        If placement = "After" Then
            destination += 1
        End If
        If previous < destination Then
            destination -= 1
        End If
        Return destination - previous
    End Function

    Function DropProblem(source As Node, target As Node, placement As String) As String
        If source = Nothing Or source.Parent = Nothing Then
            Return "The window cannot be dragged."
        End If
        If target = Nothing Then
            Return "Drop onto a visible outline row."
        End If
        If source = target Then
            Return "An element cannot be dropped onto itself."
        End If
        If placement = "Inside" Then
            If ContainsNode(source, target) Then
                Return "An element cannot be moved into one of its descendants."
            End If
            If source.Parent = target Then
                Return "The element is already inside this parent. Drop near a sibling's edge to reorder it."
            End If
            If Not CanContain(target, source.Kind) Then
                Return target.Kind & " cannot contain " & source.Kind & "."
            End If
        ElseIf placement = "Before" Or placement = "After" Then
            If target.Parent <> source.Parent Then
                Return "Drop in the centre of an eligible container to move between parents."
            End If
            If DropShift(source, target, placement) = 0 Then
                Return "The element is already in that position."
            End If
        Else
            Return "The drop position is not recognised."
        End If
        Return ""
    End Function

    Sub Drop(source As Node, target As Node, placement As String)
        Dim problem = DropProblem(source, target, placement)
        If problem <> "" Then
            Throw problem
        End If
        If placement = "Inside" Then
            Reparent(target, source)
        Else
            Move(source, DropShift(source, target, placement))
        End If
    End Sub

    Function Find(root As Node, name As String) As Node
        If UCase(root.Setting("Name", "")) = UCase(name) And name <> "" Then
            Return root
        End If
        For Each child In root.Children
            Dim found = Find(child, name)
            If found <> Nothing Then
                Return found
            End If
        Next child
        Return Nothing
    End Function

    Function NewLayout() As Node
        Dim root = New Node("Window")
        root.Attributes["Title"] = "Designed UI"
        root.Attributes["Width"] = "760"
        root.Attributes["Height"] = "480"
        root.Attributes["Responsive"] = "True"
        Return root
    End Function

    Function Add(root As Node, parent As Node, kind As String, index As Integer) As Node
        Dim child = New Node(kind)
        If kind <> "Separator" Then
            Dim number = 1
            Dim name = LCase(kind) & ToStr(number)
            While Find(root, name) <> Nothing
                number += 1
                name = LCase(kind) & ToStr(number)
            End While
            child.Attributes["Name"] = name
        End If
        Select Case kind
            Case "Label", "Button", "CheckBox", "Menu", "MenuItem"
                child.Attributes["Text"] = kind
            Case "ListBox", "ComboBox"
                child.Attributes["Items"] = "First item|Second item"
            Case "DataGrid"
                child.Attributes["Columns"] = "Name|Value"
            Case "Canvas"
                child.Attributes["Width"] = "260"
                child.Attributes["Height"] = "140"
        End Select
        If parent.Kind = "Grid" Then
            Dim row = -1
            For Each sibling In parent.Children
                row = Max(row, ToInt(sibling.Setting("Row", "0")) + ToInt(sibling.Setting("RowSpan", "1")) - 1)
            Next sibling
            child.Attributes["Row"] = ToStr(row + 1)
        End If
        Attach(parent, child, index)
        Return child
    End Function

    Function EditableProperties(node As Node) As String[]
        If node.Kind = "Window" Then
            Return Split("Title|Width|Height|Responsive|TrackResize", "|")
        End If
        Dim fields = "Name|Width|Height|Enabled|Visible"
        If node.Parent <> Nothing And node.Parent.Kind = "Grid" Then
            fields &= "|Row|Column|RowSpan|ColumnSpan"
        End If
        If IsLayout(node.Kind) Then
            fields &= "|Spacing|Responsive"
        End If
        If IsStack(node.Kind) Then
            fields &= "|Orientation|Wrap"
        End If
        Select Case node.Kind
            Case "Label", "TextBox", "Button", "Menu", "MenuItem"
                fields &= "|Text"
            Case "CheckBox"
                fields &= "|Text|Checked"
            Case "ListBox", "ComboBox"
                fields &= "|Items|SelectedIndex"
            Case "DataGrid"
                fields &= "|Columns|SelectedIndex"
            Case "Canvas"
                fields &= "|TrackInput"
        End Select
        For Each propertyName In node.Attributes.Keys()
            If InStr("|" & fields & "|", "|" & propertyName & "|") = 0 Then
                fields &= "|" & propertyName
            End If
        Next propertyName
        Return Split(fields, "|")
    End Function

    Function PropertyKind(key As String) As String
        Select Case key
            Case "Enabled", "Visible", "Checked", "Responsive", "TrackInput", "TrackResize", "Wrap"
                Return "Boolean"
            Case "Width", "Height", "Spacing", "Row", "Column", "RowSpan", "ColumnSpan", "SelectedIndex"
                Return "Integer"
            Case "Orientation"
                Return "Orientation"
            Case "Items", "Columns"
                Return "List"
        End Select
        Return "String"
    End Function

    Function NormalisedSetting(key As String, value As String) As String
        Select Case PropertyKind(key)
            Case "Boolean"
                Dim flag = LCase(Trim(value))
                If flag = "true" Then
                    Return "True"
                End If
                If flag = "false" Then
                    Return "False"
                End If
                Throw key & " needs True or False."
            Case "Orientation"
                Dim orientation = LCase(Trim(value))
                If orientation = "horizontal" Then
                    Return "Horizontal"
                End If
                If orientation = "vertical" Then
                    Return "Vertical"
                End If
                Throw "Orientation needs Horizontal or Vertical."
            Case "Integer"
                Try
                    Return ToStr(ToInt(Trim(value)))
                Catch problem As Exception
                    Throw key & " needs a whole number."
                End Try
        End Select
        If key = "Name" Then
            Return Trim(value)
        End If
        Return value
    End Function

    Function Escape(value As String) As String
        Dim escaped = Replace(value, "&", "&amp;")
        escaped = Replace(escaped, "<", "&lt;")
        escaped = Replace(escaped, ">", "&gt;")
        escaped = Replace(escaped, """", "&quot;")
        escaped = Replace(escaped, CharFromCode(9), "&#9;")
        escaped = Replace(escaped, CharFromCode(10), "&#10;")
        Return Replace(escaped, CharFromCode(13), "&#13;")
    End Function

    Function Indent(depth As Integer) As String
        Dim spaces = ""
        For index As Integer = 1 To depth
            spaces &= "  "
        Next index
        Return spaces
    End Function

    Function Markup(node As Node, depth As Integer) As String
        Dim line = CharFromCode(10)
        Dim padding = Indent(depth)
        Dim xml = padding & "<" & node.Kind
        For Each key In node.Attributes.Keys()
            xml &= " " & key & "=""" & Escape(node.Attributes[key]) & """"
        Next key
        If node.Children.Count = 0 Then
            Return xml & " />" & line
        End If
        xml &= ">" & line
        For Each child In node.Children
            xml &= Markup(child, depth + 1)
        Next child
        Return xml & padding & "</" & node.Kind & ">" & line
    End Function

    Sub Validate(xml As String)
        Dim window = New UIWindow("Validate designer layout", "Headless")
        Try
            window.LoadXml(xml)
        Finally
            window.Close()
        End Try
    End Sub

    Function LocalName(name As String) As String
        Dim parts = Split(name, ":")
        Return parts[parts.Length - 1]
    End Function

    Function CanonicalKind(name As String) As String
        Dim unqualified = LocalName(name)
        If UCase(unqualified) = "WINDOW" Then
            Return "Window"
        End If
        For Each controlKind In ControlKinds()
            If UCase(unqualified) = UCase(controlKind) Then
                Return controlKind
            End If
        Next controlKind
        Throw "The designer does not support the element " & name & "."
    End Function

    Function CanonicalAttribute(name As String) As String
        Dim unqualified = LocalName(name)
        For Each known In Split("Title|Width|Height|Responsive|TrackResize|Name|Text|Enabled|Visible|Checked|Orientation|Spacing|Row|Column|RowSpan|ColumnSpan|Items|Columns|SelectedIndex|TrackInput|Wrap", "|")
            If UCase(unqualified) = UCase(known) Then
                Return known
            End If
        Next known
        Throw "The designer cannot preserve the attribute " & name & "."
    End Function

    Function EntityText(entity As String) As String
        Select Case entity
            Case "amp"
                Return "&"
            Case "lt"
                Return "<"
            Case "gt"
                Return ">"
            Case "quot"
                Return """"
            Case "apos"
                Return "'"
        End Select
        If Left(entity, 1) <> "#" Then
            Throw "The designer cannot read the XML entity &" & entity & ";."
        End If
        Dim code = 0
        If Left(entity, 2) = "#x" Then
            For index As Integer = 3 To Len(entity)
                code = code * 16 + InStr("0123456789ABCDEF", UCase(Mid(entity, index, 1))) - 1
            Next index
        Else
            code = ToInt(Mid(entity, 2, Len(entity) - 1))
        End If
        If code <= 65535 Then
            Return CharFromCode(code)
        End If
        code -= 65536
        Return CharFromCode(55296 + code \ 1024) & CharFromCode(56320 + code Mod 1024)
    End Function

    Function Decode(value As String, attribute As Boolean) As String
        Dim line = CharFromCode(10)
        Dim carriage = CharFromCode(13)
        value = Replace(Replace(value, carriage & line, line), carriage, line)
        If attribute Then
            value = Replace(Replace(value, CharFromCode(9), " "), line, " ")
        End If
        Dim start = InStr(value, "&")
        If start = 0 Then
            Return value
        End If
        Dim decoded = Left(value, start - 1)
        While start > 0
            Dim tail = Mid(value, start + 1, Len(value) - start)
            Dim stop = InStr(tail, ";")
            If stop = 0 Then
                Throw "The designer found an incomplete XML entity."
            End If
            decoded &= EntityText(Left(tail, stop - 1))
            value = Mid(tail, stop + 1, Len(tail) - stop)
            start = InStr(value, "&")
            If start > 0 Then
                decoded &= Left(value, start - 1)
            End If
        End While
        Return decoded & value
    End Function

    Class MarkupReader
        Private Source As String
        Private Position As Integer

        Public Sub New(source As String)
            Me.Source = source
            Me.Position = 1
        End Sub

        Private Function Starts(text As String) As Boolean
            If Me.Position + Len(text) - 1 > Len(Me.Source) Then
                Return False
            End If
            Return Mid(Me.Source, Me.Position, Len(text)) = text
        End Function

        Private Sub Space()
            While Me.Position <= Len(Me.Source) And CharIsWhitespace(Mid(Me.Source, Me.Position, 1))
                Me.Position += 1
            End While
        End Sub

        Private Function Before(token As String) As String
            Dim start = Me.Position
            Dim offset = InStrAny(Me.Source, Left(token, 1), start)
            While offset > 0 And Mid(Me.Source, offset, Len(token)) <> token
                offset = InStrAny(Me.Source, Left(token, 1), offset + 1)
            End While
            If offset = 0 Then
                Throw "The designer expected " & token & " in the XML."
            End If
            Me.Position = offset
            Return Mid(Me.Source, start, offset - start)
        End Function

        Private Sub Misc()
            Me.Space()
            While Me.Starts("<!--") Or Me.Starts("<?")
                Dim stop = "-->"
                If Me.Starts("<?") Then
                    stop = "?>"
                End If
                Me.Before(stop)
                Me.Position += Len(stop)
                Me.Space()
            End While
        End Sub

        Private Function Word() As String
            Dim start = Me.Position
            While Me.Position <= Len(Me.Source)
                Dim part = Mid(Me.Source, Me.Position, 1)
                If CharIsWhitespace(part) Or InStr("=/<>", part) > 0 Then
                    Exit While
                End If
                Me.Position += 1
            End While
            Return Mid(Me.Source, start, Me.Position - start)
        End Function

        Public Function Document() As Node
            Me.Misc()
            Dim root = Me.Element()
            If root.Kind <> "Window" Then
                Throw "The designer opens XML with a Window root. Wrap a standalone control in Window before editing it."
            End If
            Return root
        End Function

        Private Function Element() As Node
            Me.Position += 1
            Dim elementName = Me.Word()
            Dim node = New Node(CanonicalKind(elementName))
            Me.Space()
            While Not Me.Starts(">") And Not Me.Starts("/>")
                Dim key = Me.Word()
                Me.Space()
                Me.Position += 1
                Me.Space()
                Dim quote = Mid(Me.Source, Me.Position, 1)
                Me.Position += 1
                Dim value = Me.Before(quote)
                Me.Position += 1
                If key <> "xmlns" And Left(key, 6) <> "xmlns:" Then
                    node.Attributes[CanonicalAttribute(key)] = Decode(value, True)
                End If
                Me.Space()
            End While
            If Me.Starts("/>") Then
                Me.Position += 2
                Return node
            End If

            Me.Position += 1
            Dim content = ""
            While Not Me.Starts("</")
                If Me.Starts("<!--") Then
                    Me.Before("-->")
                    Me.Position += 3
                ElseIf Me.Starts("<?") Then
                    Me.Before("?>")
                    Me.Position += 2
                ElseIf Me.Starts("<![CDATA[") Then
                    Me.Position += 9
                    content &= Me.Before("]]>")
                    Me.Position += 3
                ElseIf Me.Starts("<") Then
                    Dim child = Me.Element()
                    Attach(node, child, node.Children.Count)
                Else
                    content &= Decode(Me.Before("<"), False)
                End If
            End While
            Me.Before(">")
            Me.Position += 1
            If Trim(content) <> "" Then
                node.Attributes["Text"] = Trim(content)
            End If
            Return node
        End Function
    End Class

    Function ReadMarkup(xml As String) As Node
        ' The runtime rejects DTDs, unsupported namespaces, invalid values and oversized trees.
        Validate(xml)
        Dim reader = New MarkupReader(xml)
        Return reader.Document()
    End Function

    Sub WriteAtomic(path As String, content As BinaryData)
        Dim target = FullPath(path)
        Dim draft = CreateTempFile(ParentDirectory(target))
        Try
            content.Save(draft)
            ReplaceFile(draft, target)
        Finally
            If FileExists(draft) Then
                DeleteFile(draft)
            End If
        End Try
    End Sub
End Module
