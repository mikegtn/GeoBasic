Import Xml

Sub Require(ok As Boolean, message As String)
    If Not ok Then
        Throw message
    End If
End Sub

Sub Reject(markup As String)
    Try
        Dim html = Xml.RenderHtml(Xml.Parse(markup))
    Catch problem
        Return
    End Try
    Throw "Unexpected HTML output for " & markup
End Sub

Dim page = Xml.Parse("<html lang=""en""><head><title>Arrivals &amp; departures</title><style>p { color: blue }</style></head><body><form><input id=""control""/><br/><output id=""departure""/></form><p/></body></html>")
Dim field = Xml.FindById(page.Root, "control")
Dim result = Xml.FindById(page.Root, "departure")
Require(field.Name = "input" And Xml.FindById(page.Root, "Departure") = Nothing, "Find by ID")
field.Attributes["value"] = "A"" & <B>"
result.SetText("Bath & <Bristol> 🚆")
Dim before = Xml.Serialize(page)
Dim html = Xml.RenderHtml(page)
Require(Left(html, 15) = "<!doctype html>", "Missing HTML doctype")
Require(InStr(html, "value=""A&quot; &amp; &lt;B&gt;""") > 0, "Attribute escaping")
Require(InStr(html, "Bath &amp; &lt;Bristol&gt;") > 0, "Text escaping")
Require(InStr(html, "</input>") = 0 And InStr(html, "<br>") > 0 And InStr(html, "/>") = 0, "Void elements")
Require(InStr(html, "<p></p>") > 0 And InStr(html, "</output>") > 0, "Paired end tags")
Require(Xml.Serialize(page) = before, "Rendering changed the XML tree")
Dim lf = CharFromCode(10)
Dim lines = Xml.Parse("<html><body><textarea id=""note""/><PRE><!--hidden-->&#10;first</PRE><listing>&#10;&#10;second</listing><pre><b/>&#10;later</pre><p>&#10;ordinary</p></body></html>")
Dim note = Xml.FindById(lines.Root, "note")
note.SetText(lf & "message")
note.Insert(0, Xml.TextNode(""))
Dim rendered = Xml.RenderHtml(lines)
Require(InStr(rendered, "<textarea id=""note"">" & lf & lf & "message</textarea>") > 0, "Leading newline in textarea")
Require(InStr(rendered, "<PRE>" & lf & lf & "first</PRE>") > 0, "Leading newline after omitted comment")
Require(InStr(rendered, "<listing>" & lf & lf & lf & "second</listing>") > 0, "Multiple initial newlines")
Require(InStr(rendered, "<pre><b></b>" & lf & "later</pre>") > 0, "Newline after a child element")
Require(InStr(rendered, "<p>" & lf & "ordinary</p>") > 0 And note.Text() = lf & "message", "Other text and original tree")
Reject("<html><input>text</input></html>")
Reject("<html><BR><span/></BR></html>")
Reject("<html><title><b>title</b></title></html>")
Reject("<html><style>&lt;/style&gt;&lt;p&gt;</style></html>")
Reject("<html><script>bad()</script></html>")
Reject("<html><p id=""one"" ID=""two""/></html>")
Reject("<html><p/></html><html/>")
Reject("<board/>")
Print "PASS HTML rendering, element lookup and escaping"
