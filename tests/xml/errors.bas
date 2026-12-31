Import Xml

Sub BadDictionary(markup As String)
    Try
        Dim fields = Xml.ParseDictionary(markup, "r")
    Catch problem As Exception
        Return
    End Try
    Throw "Accepted lossy dictionary: " & markup
End Sub

Sub Invalid(markup As String, expected As String)
    Try
        Dim document = Xml.Parse(markup)
    Catch problem As Exception
        If InStr(LCase(problem.Message), LCase(expected)) > 0 Then
            Return
        End If
        Throw "Unexpected XML error: " & problem.Message
    End Try
    Throw "Expected XML error: " & expected
End Sub

BadDictionary("<r><x/><x/></r>")
BadDictionary("<r><x><y/></x></r>")
BadDictionary("<r><x a=""v""/></r>")
BadDictionary("<r>before<x/></r>")
BadDictionary("<r xmlns=""urn:test""><x/></r>")
BadDictionary("<r><!--keep--></r>")
BadDictionary("<r><xml:field/></r>")
BadDictionary("<other/>")
BadDictionary("<r>" & CharFromCode(160) & "<x/></r>")
BadDictionary("<r><x><!--keep--></x></r>")
BadDictionary("<r><x/>tail</r>")
BadDictionary("<?special test?><r/>")
Invalid("<r>" & CharFromCode(10) & "</q>", "line 2")
Invalid("<!DOCTYPE r SYSTEM ""not-read.dtd""><r/>", "DTD")
Invalid("<r><x:b/></r>", "line 1, column")
Dim deep = "<leaf/>"
For i As Integer = 1 To 65
    deep = "<a>" & deep & "</a>"
Next i
Invalid(deep, "depth")
Dim tree = Xml.Parse("<r><child id=""A""/><child id=""A""/></r>")
Dim child = tree.Root.Children[0]
Dim rejected = 0
Try
    Dim missing = Xml.IndexBy(tree.Root, "child", "missing")
Catch missingKey
    rejected += 1
End Try
Try
    child.MoveTo(tree.Root, 77)
Catch badIndex
    rejected += 1
End Try
If rejected <> 2 Or tree.Root.Children[0] <> child Then
    Throw "Missing index or illegal move"
End If
rejected = 0
Try
    Dim index = Xml.IndexBy(tree.Root, "child", "id")
Catch duplicate
    rejected += 1
End Try
Try
    tree.Root.Append(child)
Catch attached
    rejected += 1
End Try
Try
    tree.Root.MoveTo(child, 0)
Catch cycle
    rejected += 1
End Try
Try
    tree.Root.SetText("lost")
Catch mixed
    rejected += 1
End Try
If rejected <> 4 Or tree.Root.Children.Length <> 2 Then
    Throw "Tree safeguards failed"
End If
child.Attributes["bad name"] = "no"
Try
    Xml.Save(tree, "protected.xml")
Catch invalidName
    rejected += 1
End Try
If rejected <> 5 Or ReadText("protected.xml") <> "unchanged" Then
    Throw "Invalid save replaced the file"
End If
Dim bad = Xml.Create("r")
bad.Root.Append(New Xml.Node("Comment", "", "not--valid"))
Try
    Xml.Save(bad, "protected.xml")
Catch badComment
    rejected += 1
End Try
Try
    Dim broken = Xml.Create("p:r")
    Xml.Save(broken, "protected.xml")
Catch missingPrefix
    rejected += 1
End Try
If rejected <> 7 Or ReadText("protected.xml") <> "unchanged" Then
    Throw "Unsafe write for invalid comment or missing namespace"
End If
Dim malformed = Xml.Create("root")
malformed.Content.Append(Xml.Element("another"))
Try
    Xml.Save(malformed, "protected.xml")
Catch secondRoot
    rejected += 1
End Try
Dim odd = Xml.Create("r")
odd.Content.Attributes["oops"] = "lost"
Try
    Xml.Save(odd, "protected.xml")
Catch documentAttribute
    rejected += 1
End Try
If rejected <> 9 Or ReadText("protected.xml") <> "unchanged" Then
    Throw "Invalid document replaced the file"
End If
Print "PASS XML errors and safe replacement"
