Import Xml

Sub MustReject(markup As String, expected As String)
    Try
        Dim doc = Xml.Parse(markup)
    Catch problem As Exception
        If InStr(problem.Message, expected) > 0 Then
            Return
        End If
        Throw "Unexpected resource limit error: " & problem.Message
    End Try
    Throw "XML accepted excessive input"
End Sub

Dim many = "<a/>"
For i As Integer = 1 To 16
    many &= many
Next i
MustReject("<r>" & many & "</r>", "50000")
Dim large = "a"
For j As Integer = 1 To 20
    large &= large
Next j
MustReject("<r>" & large & "</r>", "Invalid XML")

Dim tree = Xml.Create("a")
Dim leaf = tree.Root
For level As Integer = 2 To 64
    Dim child = Xml.Element("a")
    leaf.Append(child)
    leaf = child
Next level
leaf.SetText("ok")
Dim copy = Xml.Parse(Xml.Serialize(tree))
If copy.Root.Text() <> "ok" Then
    Throw "Depth 64 should be valid"
End If
leaf.Append(Xml.Element("overflow"))
Dim rejected = 0
Try
    Xml.Save(tree, "protected.xml")
Catch tooDeep
    rejected += 1
End Try
Dim oversize = Xml.Create("r")
oversize.Root.SetText(large)
Try
    Xml.Save(oversize, "protected.xml")
Catch tooLarge
    rejected += 1
End Try
Dim rendered = ""
Transaction
    rendered = Xml.Serialize(Xml.Parse("<a>test</a>"))
End Transaction
If rendered <> "<a>test</a>" Then
    Throw "Pure XML conversion failed inside a transaction"
End If
Try
    Transaction
        Dim board = Xml.Load("board.xml")
    End Transaction
Catch readDenied
    rejected += 1
End Try
Try
    Transaction
        Xml.Save(copy, "protected.xml")
    End Transaction
Catch writeDenied
    rejected += 1
End Try
If rejected <> 4 Or ReadText("protected.xml") <> "unchanged" Then
    Throw "XML resource or transaction limits failed"
End If
Print "PASS input and output limits, transaction isolation"
