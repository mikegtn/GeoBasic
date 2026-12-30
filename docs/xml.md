# Editing XML in GeoBasic

The 0.52 development build includes `Xml.blc` alongside `HttpApi.blc`. Both `geobasic` and `geobasic-cs` resolve `Import Xml` through the usual module search order. Use the commands and runtime from the same build. The 0.51 release predates the XML reader and writer.

## Change one departure

Run the [departure board example](../examples/xml-board.bas) from the repository root. Choose an output path you are happy to replace.

```powershell
geobasic run examples/xml-board.bas examples/change.xml examples/board.xml amended.xml
```

The program reads the [change](../examples/change.xml) into a dictionary. It opens the [board](../examples/board.xml) as a document, updates the platform for `1A23` and reopens the saved file. It prints `1A23  Bath via Bristol at 10:20  Platform 4`. The second train keeps its original platform. The text before and after `<via>` stays in place.

## Flat files

```basic
Import Xml

Dim fields As Dictionary(Of String, String) = Xml.LoadDictionary("examples/change.xml", "change")
fields["platform"] = "5"
fields["status"] = "On time"
Xml.SaveDictionary(fields, "change", "next-change.xml")
```

Every direct child supplies a distinct, case-sensitive key. All values are strings. `<code>004</code>` gives `"004"` and `<empty/>` gives `""`. Spaces within a field count. Remove a field with `fields.Remove("status")`.

Use this format when the root and fields have plain names and the fields contain only text. The reader accepts an XML declaration and formatting whitespace between fields. It rejects the wrong root, repeated keys, attributes, namespaces, nested elements, comments, processing instructions and mixed content. Use the document API when those details or the order of fields matter.

| Operation | Result |
| --- | --- |
| `Xml.LoadDictionary(path, rootName)` or `Xml.ParseDictionary(markup, rootName)` | A native `Dictionary(Of String, String)` |
| `Xml.AsDictionary(doc, rootName)` | An independent copy of the fields in a compatible document |
| `Xml.FromDictionary(fields, rootName)` | A new `Xml.Document` |
| `Xml.SerializeDictionary(fields, rootName)` | XML text |
| `Xml.SaveDictionary(fields, rootName, path)` | Writes the fields to a file |

## Ordered documents

```basic
Import Xml

Dim board = Xml.Load("examples/board.xml")
Dim trains As Dictionary(Of String, Xml.Node) = Xml.IndexBy(board.Root, "service", "id")
Dim train = trains["1A23"]
train.Attributes["platform"] = "4"
Dim via = Xml.Find(train, "via")
via.SetText("via Bristol Temple Meads")
Xml.Save(board, "amended.xml")
```

`Xml.Load(path)` and `Xml.Parse(markup)` return an `Xml.Document`. `Xml.Create(rootName)` builds one with an empty root. `doc.Content` holds the whole document, including any declaration, comments, whitespace and processing instructions outside the root. `doc.Root` returns the root element. A saved document must have exactly one.

`node.Children` returns an array in document order. Each entry refers to the live node. In the example `train.Children[0]` holds `"Bath "`, `[1]` is the `via` element and `[2]` holds `" at 10:20"`. The array records positions at the time of the call. Request it again after a move. `node.Parent` gives the owner or `Nothing`.

| Operation | Effect |
| --- | --- |
| `Xml.Find(parent, name)` | First matching direct child element or `Nothing` |
| `Xml.FindById(root, id)` | First element with the exact `id` attribute value, checking the root and then its descendants in document order. Returns `Nothing` if absent. |
| `Xml.Elements(parent, name)` | All matching direct child elements in order |
| `Xml.IndexBy(parent, name, attribute)` | A dictionary of those elements keyed by the attribute value. A missing attribute or duplicate key raises an error. |
| `node.Text()` | Concatenates descendant text in document order |
| `node.SetText(value)` | Replaces text. Remove embedded elements, comments or instructions explicitly before replacing their contents. |
| `node.ChildCount` and `node.IndexOfChild(child)` | Number of children and the zero-based position of a direct child. An absent child gives `-1`. |
| `node.Contains(other)` | True for this node or any of its descendants |
| `Xml.Element(name)` and `Xml.TextNode(value)` | New unattached nodes |
| `parent.Append(child)` or `parent.Insert(index, child)` | Attaches a node without a parent. Positions start at zero and count text and comments. |
| `child.MoveTo(parent, index)` | Moves a subtree to its final position, checking bounds and cycles before detaching |
| `child.Remove()` | Detaches this node and its descendants together |

An index records the keys at the time it was built. Editing `trains["1A23"].Attributes` changes the train in the document. Removing a key from `trains` only changes the index. Rebuild it after adding, moving or removing services or changing an ID.

### Names and values

`node.Kind` distinguishes `Document`, `Element`, `Text`, `Comment`, `ProcessingInstruction` and `Declaration`. Use `Name` for an element or instruction target and `Value` for text, comment or instruction data. A declaration stores its standalone setting as `"yes"`, `"no"` or an empty string.

`Name` and the keys in `Attributes` use the spelling from the document, including prefixes and `xmlns` declarations. Lookups use `{namespace URI}localName` for names in a namespace. For `<r:service xmlns:r="urn:rail" id="1A23"/>` use `Xml.Find(parent, "{urn:rail}service")` and `node.Attribute("id")`. A default namespace applies to elements. Unprefixed attributes have no namespace. `node.Attribute(name)` returns `Nothing` if absent. `MoveTo` carries inherited bindings when they would change at the destination.

### Saving and limits

`Xml.Serialize(doc)` returns XML text. `Xml.Render(doc, True)` adds indentation where possible. Use `Serialize` for existing documents whose whitespace matters. `Xml.RenderElement(element, indent)` writes one subtree with its inherited namespace bindings, leaving the element in place. The reader treats CDATA as text and resolves character references. Quotes, line endings, entity spelling and empty element syntax can change.

`Xml.Load` detects the input encoding. `Xml.Save(doc, path)` first validates and serialises the document, then writes a temporary file in the same directory and replaces the destination. The writer uses UTF-8 and updates any XML declaration. Invalid edits leave the previous file intact.

The reader rejects DTDs and disables external resolution. Malformed XML includes the line and column when the reader supplies them. Input and output each have a limit of 1,000,000 characters, 50,000 nodes and attributes combined, and 64 nested elements. String operations work inside `Transaction`. File operations must run outside it.

## Rendering a page

`Xml.RenderHtml(doc)` writes a complete HTML document from a trusted, well-formed XML template. The root must be `html`. Use `SetText` for passenger data and assign ordinary attributes through the dictionary. Pass the result to [`HttpApi.HtmlResponse`](http-server.md#serving-an-html-page). For [partial page updates](http-server.md#updating-part-of-a-page), use `HttpApi.HtmlWithUpdates` instead. The host adds its browser script after rendering, so the template stays script-free.

```basic
Import Xml

Dim page = Xml.Parse("<html><head><title>Departures</title></head><body><output id=""departure""/></body></html>")
Dim result = Xml.FindById(page.Root, "departure")
result.SetText("Bath & Bristol")
Print Xml.RenderHtml(page)
```

The writer checks the XML tree and its limits before emitting `<!doctype html>`. It follows [HTML closing rules](https://html.spec.whatwg.org/multipage/syntax.html#void-elements). For example, `<br/>` becomes `<br>` and `<output/>` becomes `<output></output>`. A void element with children and attributes that differ only in case are errors. The writer escapes text and quoted attribute values and leaves template comments out of the response. XML saving rules are unchanged.

Keep element names, attribute names, CSS and URLs under application control. Escaping preserves text inside its HTML context. It cannot make a user-supplied URL, event handler or stylesheet safe. The writer accepts plain text in `title` and `textarea` and trusted CSS without a literal `<` in `style`. It rejects scripts and unsupported raw text elements. Use `Xml.Load` for well-formed templates only. General HTML parsing and sanitisation are outside this module's scope.

## The Canvas Designer

The [Designer](../examples/ui-designer-document.bas) uses `Xml.Parse` and `Xml.Load` to read layouts. Each control in the editor is an `Xml.Node`. Dropping a button into a grid calls `MoveTo` on that button. The Designer works out its row and checks whether the grid can contain it. `Xml.RenderElement` supplies the preview, edit history and export.

A headless `UIWindow` checks the control types, properties and bindings before the editor accepts a layout. Saving an unchanged layout preserves the original bytes. Editing a layout writes the Designer's normalised control and attribute names. Use the general document API to retain comments, namespace declarations and processing instructions when editing XML.

Run the [round-trip tests](../tests/xml_module_test.py) against a distribution with both commands. The tests use an empty user module store, compare compiled bytecode and reopen the results with independent XML readers.

```powershell
python tests/xml_module_test.py path/to/geobasic.exe path/to/geobasic-cs.exe
```
