' Editable GeoBasic UI markup, shared by the designer and its offline checks.
Module UiDesignerDocument
    Import Xml

    Function Caption(item As Xml.Node) As String
        Dim name = item.Attribute("Name").ValueOr("")
        If item.Name = "Window" Then
            Return "Window  " & item.Attribute("Title").ValueOr("Untitled")
        End If
        If name = "" Then
            Return item.Name & " (unnamed)"
        End If
        Return item.Name & "  " & name
    End Function

    Function ControlKinds() As String[]
        Return Split("Panel|StackPanel|Grid|Label|TextBox|Button|CheckBox|ListBox|ComboBox|DataGrid|Canvas|MenuBar|Menu|MenuItem|Separator", "|")
    End Function

    Function IsStack(kind As String) As Boolean
        Return kind = "Panel" Or kind = "StackPanel"
    End Function

    Function IsLayout(kind As String) As Boolean
        Return IsStack(kind) Or kind = "Grid"
    End Function

    Function CanContain(parent As Xml.Node, childKind As String) As Boolean
        Select Case parent.Name
            Case "Window"
                If childKind = "MenuBar" Then
                    For Each node In parent.Children
                        If node.Name = "MenuBar" Then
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

    Sub Attach(parent As Xml.Node, child As Xml.Node, index As Integer)
        If child.Parent = parent Then
            Return
        End If
        If child.Contains(parent) Then
            Throw "An element cannot contain itself or one of its ancestors."
        End If
        If Not CanContain(parent, child.Name) Then
            Throw parent.Name & " cannot contain " & child.Name & "."
        End If
        child.MoveTo(parent, index)
    End Sub

    Sub Reparent(parent As Xml.Node, child As Xml.Node)
        Attach(parent, child, parent.ChildCount)
        child.Attributes.Remove("Row")
        child.Attributes.Remove("Column")
        child.Attributes.Remove("RowSpan")
        child.Attributes.Remove("ColumnSpan")
        If parent.Name = "Grid" Then
            Dim row = 0
            For Each sibling In parent.Children
                If sibling <> child Then
                    row = Max(row, ToInt(sibling.Attribute("Row").ValueOr("0")) + ToInt(sibling.Attribute("RowSpan").ValueOr("1")))
                End If
            Next sibling
            child.Attributes["Row"] = ToStr(row)
        End If
    End Sub

    Sub Remove(node As Xml.Node)
        If node.Parent = Nothing Then
            Throw "The window cannot be removed."
        End If
        node.Remove()
    End Sub

    Sub Move(node As Xml.Node, direction As Integer)
        Dim parent = node.Parent
        If parent = Nothing Then
            Throw "The window cannot be moved."
        End If
        Dim index = parent.IndexOfChild(node)
        Dim destination = index + direction
        If destination < 0 Or destination >= parent.ChildCount Then
            Throw "The selected element is already at that end of its parent."
        End If
        node.MoveTo(parent, destination)
    End Sub

    Function DropShift(source As Xml.Node, target As Xml.Node, placement As String) As Integer
        Dim previous = source.Parent.IndexOfChild(source)
        Dim destination = source.Parent.IndexOfChild(target)
        If placement = "After" Then
            destination += 1
        End If
        If previous < destination Then
            destination -= 1
        End If
        Return destination - previous
    End Function

    Function DropProblem(source As Xml.Node, target As Xml.Node, placement As String) As String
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
            If source.Contains(target) Then
                Return "An element cannot be moved into one of its descendants."
            End If
            If source.Parent = target Then
                Return "The element is already inside this parent. Drop near a sibling's edge to reorder it."
            End If
            If Not CanContain(target, source.Name) Then
                Return target.Name & " cannot contain " & source.Name & "."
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

    Sub Drop(source As Xml.Node, target As Xml.Node, placement As String)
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

    Function Find(root As Xml.Node, name As String) As Xml.Node
        If UCase(root.Attribute("Name").ValueOr("")) = UCase(name) And name <> "" Then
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

    Function NewLayout() As Xml.Node
        Dim root = Xml.Element("Window")
        root.Attributes["Title"] = "Designed UI"
        root.Attributes["Width"] = "760"
        root.Attributes["Height"] = "480"
        root.Attributes["Responsive"] = "True"
        Return root
    End Function

    Function Add(root As Xml.Node, parent As Xml.Node, kind As String, index As Integer) As Xml.Node
        Dim child = Xml.Element(kind)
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
        If parent.Name = "Grid" Then
            Dim row = -1
            For Each sibling In parent.Children
                row = Max(row, ToInt(sibling.Attribute("Row").ValueOr("0")) + ToInt(sibling.Attribute("RowSpan").ValueOr("1")) - 1)
            Next sibling
            child.Attributes["Row"] = ToStr(row + 1)
        End If
        Attach(parent, child, index)
        Return child
    End Function

    Function EditableProperties(node As Xml.Node) As String[]
        If node.Name = "Window" Then
            Return Split("Title|Width|Height|Responsive|TrackResize", "|")
        End If
        Dim fields = "Name|Width|Height|Enabled|Visible"
        If node.Parent <> Nothing And node.Parent.Name = "Grid" Then
            fields &= "|Row|Column|RowSpan|ColumnSpan"
        End If
        If IsLayout(node.Name) Then
            fields &= "|Spacing|Responsive"
        End If
        If IsStack(node.Name) Then
            fields &= "|Orientation|Wrap"
        End If
        Select Case node.Name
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

    Function Indent(depth As Integer) As String
        Dim spaces = ""
        For index As Integer = 1 To depth
            spaces &= "  "
        Next index
        Return spaces
    End Function

    Function Markup(root As Xml.Node) As String
        Return Xml.RenderElement(root, True) & CharFromCode(10)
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

    Function FromElement(element As Xml.Node) As Xml.Node
        Dim item = Xml.Element(CanonicalKind(element.Name))
        For Each pair In element.Attributes
            If pair.Key <> "xmlns" And Left(pair.Key, 6) <> "xmlns:" Then
                item.Attributes[CanonicalAttribute(pair.Key)] = pair.Value
            End If
        Next pair
        Dim parts = New List(Of String)()
        For Each child In element.Children
            Select Case child.Kind
                Case "Element"
                    Attach(item, FromElement(child), item.ChildCount)
                Case "Text"
                    parts.Add(child.Value)
            End Select
        Next child
        Dim content = Trim(Join(parts.ToArray(), ""))
        If content <> "" Then
            item.Attributes["Text"] = content
        End If
        Return item
    End Function

    Function FromDocument(doc As Xml.Document) As Xml.Node
        Dim root = FromElement(doc.Root)
        If root.Name <> "Window" Then
            Throw "The designer opens XML with a Window root. Wrap a standalone control in Window before editing it."
        End If
        Return root
    End Function

    Function ReadMarkup(source As String) As Xml.Node
        Validate(source)
        Return FromDocument(Xml.Parse(source))
    End Function

    Function LoadLayout(path As String) As Xml.Node
        Dim doc = Xml.Load(path)
        Validate(Xml.Serialize(doc))
        Return FromDocument(doc)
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
