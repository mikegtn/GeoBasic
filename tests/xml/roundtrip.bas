Import Xml

Sub Require(condition As Boolean, message As String)
    If Not condition Then
        Throw message
    End If
End Sub

Dim fields As Dictionary(Of String, String) = Xml.LoadDictionary("service.xml", "service")
Require(fields["code"] = "004" And fields["Code"] = "Other", "Case or leading zero lost")
Require(fields["empty"] = "" And fields["blank"] = "  ", "Empty or blank value lost")
fields.Remove("Code")
fields["platform"] = "4"
fields["status"] = "Bristol & Bath <🚆>"
Xml.SaveDictionary(fields, "service", "service.xml")
Dim saved = Xml.LoadDictionary("service.xml", "service")
Require(saved.Count = 5 And Not saved.ContainsKey("Code"), "Dictionary edit")
Require(saved["status"] = fields["status"], "Dictionary escaping")
Dim flat = Xml.ParseDictionary(Xml.SerializeDictionary(saved, "service"), "service")
Require(flat["platform"] = "4", "Dictionary strings")

Dim board = Xml.Load("board.xml")
Dim trains As Dictionary(Of String, Xml.Node) = Xml.IndexBy(board.Root, "service", "id")
Dim train = trains["1A23"]
train.Attributes["platform"] = "4"
trains.Remove("1B07")
Require(Xml.Elements(board.Root, "service").Count = 2, "Index must not own nodes")
Dim via = Xml.Find(train, "via")
Require(via.Parent = train And via.Text() = "via Bristol", "Find mixed content")
Require(train.Children[0].Value = "Bath " And train.Children[2].Value = " at 10:20", "Ordered text")
Xml.Save(board, "amended.xml")
Dim again = Xml.Parse(Xml.Serialize(Xml.Load("amended.xml")))
Require(Xml.Find(again.Root, "service").Attributes["platform"] = "4", "Saved edit")
Require(Xml.Find(again.Root, "absent") = Nothing, "Missing child")
Dim item = Xml.Find(again.Root, "{urn:rail}note")
Require(item.Text() = "Note & text" And item.Attributes["r:id"] = "N1", "Namespace or CDATA")
Require(Xml.Find(again.Root, "{urn:other}note").Text() = "Other", "Default namespace")

Dim tree = Xml.Parse("<a><b/><c/></a>")
Dim child = Xml.Element("d")
child.SetText("new & edited")
tree.Root.Insert(1, child)
child.MoveTo(tree.Root.Children[0], 0)
Require(tree.Root.Children[0].Children[0] = child, "Move to another parent")
child.Remove()
Require(child.Parent = Nothing, "Detach")
tree.Root.Append(child)
child.SetText("changed")
Require(Xml.Find(tree.Root, "d").Text() = "changed", "Append and replace text")
Xml.Save(tree, "edited.xml")
Print "PASS dictionaries, ordered XML, namespaces, file and tree edits"
