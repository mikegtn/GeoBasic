' Editable XML. Documents own an ordered tree. Dictionaries and child
' snapshots refer to the same nodes without owning their position.
Module Xml
    Class Node
        Private nodeKind As String
        Private owner As Node
        Private items As List(Of Node)
        Public Name As String
        Public Value As String
        Public Attributes As Dictionary(Of String, String)

        Public Sub New(kind As String, name As String, value As String)
            Me.nodeKind = kind
            Me.Name = name
            Me.Value = value
            Me.Attributes = New Dictionary(Of String, String)()
            Me.items = New List(Of Node)()
        End Sub

        Public ReadOnly Property Kind As String
            Get
                Return Me.nodeKind
            End Get
        End Property

        Public ReadOnly Property Parent As Node
            Get
                Return Me.owner
            End Get
        End Property

        Public ReadOnly Property Children As Node[]
            Get
                Return Me.items.ToArray()
            End Get
        End Property

        Public ReadOnly Property ChildCount As Integer
            Get
                Return Me.items.Count
            End Get
        End Property

        Public Function IndexOfChild(child As Node) As Integer
            For index As Integer = 0 To Me.items.Count - 1
                If Me.items[index] = child Then
                    Return index
                End If
            Next index
            Return -1
        End Function

        Public Function Contains(node As Node) As Boolean
            Dim current = node
            While current <> Nothing
                If current = Me Then
                    Return True
                End If
                current = current.owner
            End While
            Return False
        End Function

        Private Sub CheckInsert(child As Node, position As Integer)
            If Me.Kind <> "Element" And Me.Kind <> "Document" Then
                Throw "Only an element or document can contain children."
            End If
            If child = Nothing Or child.Kind = "Document" Then
                Throw "Expected an XML child node."
            End If
            Dim limit = Me.items.Count
            If child.owner = Me Then
                limit -= 1
            End If
            If position < 0 Or position > limit Then
                Throw "XML child index is out of range."
            End If
            If child.Contains(Me) Then
                Throw "An XML node cannot contain itself or one of its ancestors."
            End If
        End Sub

        Public Sub Insert(position As Integer, child As Node)
            Me.CheckInsert(child, position)
            If child.owner <> Nothing Then
                Throw "This node already has a parent. Use MoveTo to move it."
            End If
            Me.items.Insert(position, child)
            child.owner = Me
        End Sub

        Public Sub Append(child As Node)
            Me.Insert(Me.items.Count, child)
        End Sub

        Private Function Binding(key As String) As String
            Dim current As Node = Me
            While current <> Nothing
                If current.Attributes.ContainsKey(key) Then
                    Return current.Attributes[key]
                End If
                current = current.Parent
            End While
            Return ""
        End Function

        ' Preserve the meaning of inherited names when a subtree is moved
        ' or rendered on its own. A local declaration always takes precedence.
        Private Sub CopyBindings(attributes As Dictionary(Of String, String), destination As Node)
            Dim bindings = New Dictionary(Of String, String)()
            Dim current = Me.owner
            While current <> Nothing
                For Each pair In current.Attributes
                    If Left(pair.Key, 6) = "xmlns:" And Not bindings.ContainsKey(pair.Key) Then
                        bindings.Add(pair.Key, pair.Value)
                    End If
                Next pair
                current = current.Parent
            End While
            bindings.Add("xmlns", Me.owner.Binding("xmlns"))
            For Each entry In bindings
                Dim inherited = ""
                If destination <> Nothing Then
                    inherited = destination.Binding(entry.Key)
                End If
                If entry.Value <> inherited And Not attributes.ContainsKey(entry.Key) Then
                    attributes.Add(entry.Key, entry.Value)
                End If
            Next entry
        End Sub

        Private Sub Detach(destination As Node)
            If Me.owner = Nothing Then
                Throw "The node has no parent."
            End If
            If Me.Kind = "Element" And Me.owner <> destination Then
                Me.CopyBindings(Me.Attributes, destination)
            End If
            Me.owner.items.Remove(Me)
            Me.owner = Nothing
        End Sub

        Public Sub Remove()
            Me.Detach(Nothing)
        End Sub

        ' The index describes the final position, including moves within one parent.
        Public Sub MoveTo(destination As Node, position As Integer)
            destination.CheckInsert(Me, position)
            If Me.owner <> Nothing Then
                Me.Detach(destination)
            End If
            destination.Insert(position, Me)
        End Sub

        Private Sub CollectText(parts As List(Of String))
            If Me.Kind = "Text" Then
                parts.Add(Me.Value)
            Else
                For Each child In Me.items
                    child.CollectText(parts)
                Next child
            End If
        End Sub

        Public Function Text() As String
            Dim parts = New List(Of String)()
            Me.CollectText(parts)
            Return Join(parts.ToArray(), "")
        End Function

        Public Sub SetText(value As String)
            If Me.Kind = "Text" Then
                Me.Value = value
                Return
            End If
            If Me.Kind <> "Element" Then
                Throw "SetText requires an element or text node."
            End If
            For Each child In Me.items
                If child.Kind <> "Text" Then
                    Throw "SetText would discard markup. Remove the children explicitly first."
                End If
            Next child
            For Each previous In Me.items
                previous.owner = Nothing
            Next previous
            Me.items.Clear()
            Me.Append(TextNode(value))
        End Sub

        ' Resolve prefixes at the point of use, including after reparenting.
        Public Function ExpandedName(qualified As String, attribute As Boolean) As String
            Dim colon = InStr(qualified, ":")
            Dim local = qualified
            Dim key = "xmlns"
            If colon > 0 Then
                Dim prefix = Left(qualified, colon - 1)
                local = Right(qualified, Len(qualified) - colon)
                If prefix = "xmlns" Then
                    Return "{http://www.w3.org/2000/xmlns/}" & local
                End If
                If prefix = "xml" Then
                    Return "{http://www.w3.org/XML/1998/namespace}" & local
                End If
                key &= ":" & prefix
            ElseIf attribute Then
                If qualified = "xmlns" Then
                    Return "{http://www.w3.org/2000/xmlns/}xmlns"
                End If
                Return local
            End If
            Dim uri = Me.Binding(key)
            If uri <> "" Then
                Return "{" & uri & "}" & local
            End If
            If colon > 0 Then
                Throw "Undeclared XML prefix in " & qualified
            End If
            Return local
        End Function

        Public Function Attribute(name As String) As String?
            If Left(name, 1) <> "{" Then
                If name <> "xmlns" And InStr(name, ":") = 0 And Me.Attributes.ContainsKey(name) Then
                    Return Me.Attributes[name]
                End If
                Return Nothing
            End If
            For Each pair In Me.Attributes
                If Me.ExpandedName(pair.Key, True) = name Then
                    Return pair.Value
                End If
            Next pair
            Return Nothing
        End Function

        Public Sub Emit(events As List(Of Dictionary(Of String, String)), depth As Integer)
            If depth > 64 Or events.Count >= 100000 Then
                Throw "XML exceeds the document size or depth limit."
            End If
            Dim entry = New Dictionary(Of String, String)()
            entry.Add("#kind", Me.Kind)
            If Me.Kind = "Element" Then
                entry.Add("#name", Me.Name)
                If Me.Value <> "" Then
                    Throw "Use SetText or append a text node to change element content."
                End If
                For Each pair In Me.Attributes
                    If Left(pair.Key, 1) = "#" Then
                        Throw "Invalid XML attribute name."
                    End If
                    entry.Add(pair.Key, pair.Value)
                Next pair
                If depth = 0 And Me.owner <> Nothing And Me.owner.Kind = "Element" Then
                    Me.CopyBindings(entry, Nothing)
                End If
            Else
                If Me.Kind <> "Text" And Me.Kind <> "Comment" And Me.Kind <> "ProcessingInstruction" And Me.Kind <> "Declaration" Then
                    Throw "Invalid XML node kind."
                End If
                If Me.Attributes.Count <> 0 Then
                    Throw "Only XML elements can have attributes."
                End If
                If Me.Kind = "ProcessingInstruction" Then
                    entry.Add("#name", Me.Name)
                End If
                entry.Add("#value", Me.Value)
            End If
            events.Add(entry)
            If Me.Kind = "Element" Then
                For Each child In Me.items
                    child.Emit(events, depth + 1)
                Next child
                Dim closing = New Dictionary(Of String, String)()
                closing.Add("#kind", "End")
                events.Add(closing)
            End If
        End Sub
    End Class

    Class Document
        Private container As Node

        Public Sub New()
            Me.container = New Node("Document", "", "")
        End Sub

        Public ReadOnly Property Content As Node
            Get
                Return Me.container
            End Get
        End Property

        Public Sub CheckContent()
            If Me.Content.Name <> "" Or Me.Content.Value <> "" Or Me.Content.Attributes.Count <> 0 Then
                Throw "Only document children can hold XML data."
            End If
        End Sub

        Public ReadOnly Property Root As Node
            Get
                For Each child In Me.Content.Children
                    If child.Kind = "Element" Then
                        Return child
                    End If
                Next child
                Throw "The XML document has no root element."
            End Get
        End Property
    End Class

    Function Element(name As String) As Node
        Return New Node("Element", name, "")
    End Function

    Function TextNode(value As String) As Node
        Return New Node("Text", "", value)
    End Function

    Function Create(rootName As String) As Document
        Dim result = New Document()
        result.Content.Append(Element(rootName))
        Return result
    End Function

    Function Elements(parent As Node, name As String) As List(Of Node)
        Dim matches = New List(Of Node)()
        For Each child In parent.Children
            If child.Kind = "Element" And child.ExpandedName(child.Name, False) = name Then
                matches.Add(child)
            End If
        Next child
        Return matches
    End Function

    Function Find(parent As Node, name As String) As Node
        For Each child In parent.Children
            If child.Kind = "Element" And child.ExpandedName(child.Name, False) = name Then
                Return child
            End If
        Next child
        Return Nothing
    End Function

    Function FindById(root As Node, id As String) As Node
        If root.Kind = "Element" And root.Attribute("id") = id Then
            Return root
        End If
        For Each child In root.Children
            If child.Kind = "Element" Then
                Dim found = FindById(child, id)
                If found <> Nothing Then
                    Return found
                End If
            End If
        Next child
        Return Nothing
    End Function

    Function IndexBy(parent As Node, name As String, attribute As String) As Dictionary(Of String, Node)
        Dim result = New Dictionary(Of String, Node)()
        For Each child In Elements(parent, name)
            Dim key = child.Attribute(attribute)
            If key = Nothing Then
                Throw "Missing XML index attribute " & attribute
            End If
            Dim value = ToStr(key)
            If result.ContainsKey(value) Then
                Throw "Duplicate XML index key " & value
            End If
            result.Add(value, child)
        Next child
        Return result
    End Function

    Function FromEvents(events As List(Of Dictionary(Of String, String))) As Document
        Dim result = New Document()
        Dim current = result.Content
        For Each entry In events
            Dim kind = entry["#kind"]
            If kind = "End" Then
                current = current.Parent
            Else
                Dim child = New Node(kind, "", "")
                For Each pair In entry
                    Select Case pair.Key
                        Case "#name"
                            child.Name = pair.Value
                        Case "#value"
                            child.Value = pair.Value
                        Case "#kind"
                            ' The constructor already set the node kind.
                        Case Else
                            child.Attributes.Add(pair.Key, pair.Value)
                    End Select
                Next pair
                current.Append(child)
                If kind = "Element" Then
                    current = child
                End If
            End If
        Next entry
        Return result
    End Function

    Function Parse(markup As String) As Document
        Return FromEvents(XmlParseEvents(markup))
    End Function

    Function Load(path As String) As Document
        Return FromEvents(XmlReadEvents(path))
    End Function

    Function Render(doc As Document, indent As Boolean) As String
        doc.CheckContent()
        Dim events = New List(Of Dictionary(Of String, String))()
        For Each child In doc.Content.Children
            child.Emit(events, 0)
        Next child
        Return XmlEventsText(events, indent)
    End Function

    Function Serialize(doc As Document) As String
        Return Render(doc, False)
    End Function

    ' Templates and their CSS are application code. Put data in text nodes
    ' and ordinary attributes. HTML has different closing rules from XML.
    Class HtmlWriter
        Private parts As List(Of String)
        Private length As Integer

        Private Sub Write(value As String)
            Me.length += Len(value)
            If Me.length > 1000000 Then
                Throw "HTML exceeds 1000000 characters."
            End If
            Me.parts.Add(value)
        End Sub

        Private Function Escape(value As String) As String
            Dim escaped = Replace(value, "&", "&amp;")
            escaped = Replace(escaped, "<", "&lt;")
            escaped = Replace(escaped, ">", "&gt;")
            Return Replace(escaped, CharFromCode(13), "&#13;")
        End Function

        Private Sub WriteElement(item As Node)
            Dim tag = LCase(item.Name)
            Select Case tag
                Case "script", "noscript", "iframe", "xmp", "noembed", "noframes", "plaintext"
                    Throw "Unsupported HTML element " & tag
            End Select
            Me.Write("<" & item.Name)
            Dim seen = New Dictionary(Of String, Boolean)()
            For Each pair In item.Attributes
                Dim key = LCase(pair.Key)
                If seen.ContainsKey(key) Then
                    Throw "Duplicate HTML attribute " & key
                End If
                seen.Add(key, True)
                Dim value = Replace(Me.Escape(pair.Value), """", "&quot;")
                Me.Write(" " & pair.Key & "=""" & value & """")
            Next pair
            Me.Write(">")
            Select Case tag
                Case "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"
                    If item.ChildCount <> 0 Then
                        Throw "HTML void element " & tag & " cannot have children."
                    End If
                    Return
            End Select

            Dim contentStart = Me.length
            For Each child In item.Children
                If tag = "style" Or tag = "title" Or tag = "textarea" Then
                    If child.Kind <> "Text" Then
                        Throw tag & " requires plain text."
                    End If
                End If
                Select Case child.Kind
                    Case "Element"
                        Me.WriteElement(child)
                    Case "Text"
                        If tag = "style" Then
                            ' HTML reads style as raw text. Never allow an end tag in CSS.
                            If InStr(child.Value, "<") > 0 Then
                                Throw "A style block cannot contain a less-than sign."
                            End If
                            Me.Write(child.Value)
                        Else
                            ' HTML discards a single LF immediately after these start tags.
                            ' Empty text and omitted comments do not advance the output.
                            If Me.length = contentStart And (tag = "textarea" Or tag = "pre" Or tag = "listing") And Left(child.Value, 1) = CharFromCode(10) Then
                                Me.Write(CharFromCode(10))
                            End If
                            Me.Write(Me.Escape(child.Value))
                        End If
                    Case "Comment"
                        ' Template comments stay on the server.
                    Case Else
                        Throw "Unsupported HTML content " & child.Kind
                End Select
            Next child
            Me.Write("</" & item.Name & ">")
        End Sub

        Public Function RenderPage(doc As Document) As String
            ' Reuse XML validation for edited names, structure, characters and limits.
            Serialize(doc)
            If LCase(doc.Root.Name) <> "html" Then
                Throw "An HTML page needs an html root."
            End If
            Me.parts = New List(Of String)()
            Me.length = 0
            Me.Write("<!doctype html>" & CharFromCode(10))
            Me.WriteElement(doc.Root)
            Return Join(Me.parts.ToArray(), "")
        End Function
    End Class

    Function RenderHtml(doc As Document) As String
        Dim writer = New HtmlWriter()
        Return writer.RenderPage(doc)
    End Function

    ' Render a subtree without changing its owner or attributes.
    Function RenderElement(element As Node, indent As Boolean) As String
        If element.Kind <> "Element" Then
            Throw "Expected an XML element."
        End If
        Dim events = New List(Of Dictionary(Of String, String))()
        element.Emit(events, 0)
        Return XmlEventsText(events, indent)
    End Function

    Sub Save(doc As Document, path As String)
        Dim output = Serialize(doc)
        Dim target = FullPath(path)
        Dim draft = CreateTempFile(ParentDirectory(target))
        Try
            WriteText(draft, output)
            ReplaceFile(draft, target)
        Finally
            If FileExists(draft) Then
                DeleteFile(draft)
            End If
        End Try
    End Sub

    Function AsDictionary(doc As Document, rootName As String) As Dictionary(Of String, String)
        doc.CheckContent()
        Dim result = New Dictionary(Of String, String)()
        Dim root = doc.Root
        ' Trim also removes non-breaking spaces, which are data in XML.
        Dim spacing = " " & CharFromCode(9) & CharFromCode(10) & CharFromCode(13)
        Dim advice = " Use Xml.Load or Xml.Parse for a document tree."
        If root.Name <> rootName Or root.Value <> "" Or root.Attributes.Count > 0 Or InStr(root.Name, ":") > 0 Then
            Throw "Expected a plain " & rootName & " root element." & advice
        End If
        For Each top In doc.Content.Children
            If top <> root And top.Kind <> "Declaration" And Not (top.Kind = "Text" And InStrNotAny(top.Value, spacing, 1) = 0) Then
                Throw "The document contains extra markup." & advice
            End If
        Next top
        For Each child In root.Children
            If child.Kind = "Element" Then
                If InStr(child.Name, ":") > 0 Then
                    Throw "Namespaced XML field " & child.Name & "." & advice
                End If
                If child.Attributes.Count > 0 Or child.Value <> "" Or result.ContainsKey(child.Name) Then
                    Throw "Repeated or attributed XML field " & child.Name & "." & advice
                End If
                For Each part In child.Children
                    If part.Kind <> "Text" Then
                        Throw "Nested XML content in " & child.Name & "." & advice
                    End If
                Next part
                result.Add(child.Name, child.Text())
            ElseIf child.Kind <> "Text" Or InStrNotAny(child.Value, spacing, 1) <> 0 Then
                Throw "The root contains mixed content or extra markup." & advice
            End If
        Next child
        Return result
    End Function

    Function ParseDictionary(markup As String, rootName As String) As Dictionary(Of String, String)
        Return AsDictionary(Parse(markup), rootName)
    End Function

    Function LoadDictionary(path As String, rootName As String) As Dictionary(Of String, String)
        Return AsDictionary(Load(path), rootName)
    End Function

    Function FromDictionary(fields As Dictionary(Of String, String), rootName As String) As Document
        If InStr(rootName, ":") > 0 Then
            Throw "A dictionary needs a root without a namespace."
        End If
        Dim doc = Create(rootName)
        Dim root = doc.Root
        For Each pair In fields
            If InStr(pair.Key, ":") > 0 Then
                Throw "A dictionary needs field names without namespaces."
            End If
            Dim child = Element(pair.Key)
            child.SetText(pair.Value)
            root.Append(child)
        Next pair
        Return doc
    End Function

    Function SerializeDictionary(fields As Dictionary(Of String, String), rootName As String) As String
        Return Serialize(FromDictionary(fields, rootName))
    End Function

    Sub SaveDictionary(fields As Dictionary(Of String, String), rootName As String, path As String)
        Save(FromDictionary(fields, rootName), path)
    End Sub
End Module
