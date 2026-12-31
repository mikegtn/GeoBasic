Import "ui-designer-document.bas"
Import Xml

Dim layout As Xml.Node = UiDesignerDocument.LoadLayout("layout.xml")
Dim label = UiDesignerDocument.Find(layout, "caption")
Dim button = UiDesignerDocument.Find(layout, "next")
If label.Attribute("Text") <> "First & last" Or button.Attribute("Text") <> "Go 🚆" Then
    Throw "The designer did not read the label and button."
End If
Dim panel = Xml.Find(layout, "StackPanel")
If Xml.Find(panel, "Label") <> label Or label.Parent <> panel Then
    Throw "The designer must edit the live XML nodes."
End If
label.Attributes["Text"] = "Bristol & Bath" & CharFromCode(10) & "<Platform ""4"">"
UiDesignerDocument.Move(button, -1)
Dim markup = UiDesignerDocument.Markup(layout)
If layout.Parent <> Nothing Or panel.Children[0] <> button Then
    Throw "Rendering changed the layout or failed to move the original button."
End If
Dim doc As Xml.Document = New Xml.Document()
doc.Content.Append(layout)
Xml.Save(doc, "updated.xml")
Dim opened = UiDesignerDocument.LoadLayout("updated.xml")
If opened.Children[0].Children[0].Attribute("Name") <> "next" Then
    Throw "The control move was lost."
End If
Dim window = New UIWindow("Test XML", "Headless")
Try
    window.LoadFile("updated.xml")
    If window.Find("caption").Text <> label.Attributes["Text"] Then
        Throw "The runtime lost the edited caption."
    End If
Finally
    window.Close()
End Try
Print "PASS Designer import, edit, move, save and reopen through UIWindow"
