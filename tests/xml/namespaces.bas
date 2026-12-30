Import Xml

Sub Require(condition As Boolean, message As String)
    If Not condition Then
        Throw message
    End If
End Sub

Dim doc = Xml.Parse("<r xmlns=""urn:r"" xmlns:q=""urn:q""><one><q:item xmlns:a=""urn:id"" a:id=""A"" xml:lang=""en""><note/></q:item></one><two xmlns=""urn:other"" xmlns:q=""urn:different""/></r>")
Dim group = Xml.Find(doc.Root, "{urn:r}one")
Dim indexed = Xml.IndexBy(group, "{urn:q}item", "{urn:id}id")
Dim item = indexed["A"]
Require(item.Attribute("{http://www.w3.org/XML/1998/namespace}lang") = "en", "xml:lang")
Dim single = Xml.Parse(Xml.RenderElement(item, False))
Require(Xml.Find(single.Root, "{urn:r}note") <> Nothing, "A rendered subtree needs its inherited default namespace")
Require(item.Parent = group And Not item.Attributes.ContainsKey("xmlns:q"), "Rendering mutated the original tree")
Dim destination = Xml.Find(doc.Root, "{urn:other}two")
item.MoveTo(destination, 0)
Dim copy = Xml.Parse(Xml.Serialize(doc))
Dim moved = Xml.Find(Xml.Find(copy.Root, "{urn:other}two"), "{urn:q}item")
Require(moved <> Nothing, "Moving an element changed its namespace")
Require(Xml.Find(moved, "{urn:r}note") <> Nothing, "Moving the subtree changed the default namespace")
Require(moved.Attribute("{urn:id}id") = "A", "Lost a prefixed attribute")
Dim plain = Xml.Parse("<r><child id=""t""/><dest xmlns=""urn:dest""/></r>")
Dim first = plain.Root.Children[0]
first.MoveTo(plain.Root.Children[1], 0)
Dim restored = Xml.Parse(Xml.Serialize(plain))
Require(Xml.Find(restored.Root.Children[0], "child") <> Nothing, "Lost the empty default namespace")
Dim note = Xml.Parse("<n xmlns=""urn:n"" id=""4""/>")
Require(note.Root.Attribute("id") = "4", "Default namespace applied to an unqualified attribute")
Print "PASS expanded names, namespace bindings and subtree moves"
