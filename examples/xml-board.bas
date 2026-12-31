' geobasic run examples/xml-board.bas examples/change.xml examples/board.xml amended.xml
Import Xml

Dim paths = Arguments()
If paths.Length <> 3 Then
    Throw "Supply the change, the departure board and an output filename."
End If

Dim change As Dictionary(Of String, String) = Xml.LoadDictionary(paths[0], "change")
Dim board = Xml.Load(paths[1])
Dim trains As Dictionary(Of String, Xml.Node) = Xml.IndexBy(board.Root, "service", "id")
Dim code = change["id"]
If Not trains.ContainsKey(code) Then
    Throw "No service " & code & " on this board."
End If

Dim train = trains[code]
train.Attributes["platform"] = change["platform"]
Xml.Save(board, paths[2])

Dim reopened = Xml.Load(paths[2])
Dim saved = Xml.IndexBy(reopened.Root, "service", "id")
Print code & "  " & saved[code].Text() & "  Platform " & saved[code].Attributes["platform"]
