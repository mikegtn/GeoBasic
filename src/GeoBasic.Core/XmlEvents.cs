using System.Text;
using System.Xml;

namespace GeoBasic.Core;

// The packaged Xml module owns the tree. Only an ordered sequence of native
// string dictionaries crosses the runtime boundary. '#' cannot start an XML
// name, so event metadata never collides with an attribute (including xmlns).
internal static class XmlEvents
{
    internal const string EventList = "List(Of Dictionary(Of String,String))";
    private const int MaxCharacters = 1_000_000;
    private const int MaxNodes = 50_000;
    private const int MaxDepth = 64;

    private static XmlReaderSettings Settings => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxCharacters
    };

    internal static BasicList Parse(string text, SourceSpan span, CancellationToken cancellation)
    {
        using var input = new StringReader(text);
        return ReadEvents(() => XmlReader.Create(input, Settings), span, cancellation);
    }

    internal static BasicList Read(string path, SourceSpan span, CancellationToken cancellation)
    {
        // A path always names a local file. Let the XML reader detect its encoding.
        using var input = File.OpenRead(path);
        return ReadEvents(() => XmlReader.Create(input, Settings), span, cancellation);
    }

    private static BasicList ReadEvents(Func<XmlReader> open, SourceSpan span, CancellationToken cancellation)
    {
        var result = new BasicList("Dictionary(Of String,String)");
        int nodes = 0;
        BasicDictionary Add(string kind, string? name = null, string? value = null)
        {
            var entry = new BasicDictionary("String", "String");
            entry.Set("#kind", kind, span);
            if (name != null) entry.Set("#name", name, span);
            if (value != null) entry.Set("#value", value, span);
            result.Invoke("Add", [entry], span);
            return entry;
        }

        try
        {
            using var reader = open();
            while (reader.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                if (reader.NodeType != XmlNodeType.EndElement)
                    CheckSize(nodes += 1 + reader.AttributeCount, span);
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        if (reader.Depth >= MaxDepth) throw new BasicException(span, $"XML exceeds depth {MaxDepth}.");
                        var element = Add("Element", reader.Name);
                        if (reader.MoveToFirstAttribute())
                        {
                            do { element.Set(reader.Name, reader.Value, span); } while (reader.MoveToNextAttribute());
                            reader.MoveToElement();
                        }
                        if (reader.IsEmptyElement) Add("End");
                        break;
                    case XmlNodeType.EndElement:
                        Add("End");
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        Add("Text", value: reader.Value);
                        break;
                    case XmlNodeType.Comment:
                        Add("Comment", value: reader.Value);
                        break;
                    case XmlNodeType.ProcessingInstruction:
                        Add("ProcessingInstruction", reader.Name, reader.Value);
                        break;
                    case XmlNodeType.XmlDeclaration:
                        Add("Declaration", value: reader.GetAttribute("standalone") ?? "");
                        break;
                    default:
                        throw new BasicException(span, $"Unsupported XML node {reader.NodeType}.");
                }
            }
            return result;
        }
        catch (XmlException error)
        {
            var location = error.LineNumber > 0 ? $" at line {error.LineNumber}, column {error.LinePosition}" : "";
            throw new BasicException(span, $"Invalid XML{location}: {error.Message}");
        }
    }

    internal static string Render(BasicList? events, bool indent, SourceSpan span, CancellationToken cancellation)
    {
        if (events == null || events.Count > MaxNodes * 2)
            throw new BasicException(span, "Missing or oversized XML event list.");
        try
        {
            using var text = new LimitedWriter();
            var options = new XmlWriterSettings
            {
                OmitXmlDeclaration = true, Indent = indent, NewLineChars = "\n",
                NewLineHandling = NewLineHandling.Entitize, WriteEndDocumentOnClose = false
            };
            using var writer = XmlWriter.Create(text, options);
            var namespaces = new XmlNamespaceManager(new NameTable());
            int depth = 0, nodes = 0;
            bool root = false;
            foreach (var item in events.Values)
            {
                cancellation.ThrowIfCancellationRequested();
                if (item is not BasicDictionary entry) throw new XmlException("Missing XML event.");
                var fields = entry.Entries.ToDictionary(pair => (string)pair.Key, pair => (string)pair.Value.Value!);
                if (!fields.Remove("#kind", out string? kind)) throw new XmlException("Missing XML event kind.");
                fields.Remove("#name", out string? name);
                fields.Remove("#value", out string? value);
                if (kind != "End") CheckSize(nodes += 1 + fields.Count, span);
                if (kind != "Element" && fields.Count != 0) throw new XmlException("Only elements can have attributes.");
                switch (kind)
                {
                    case "Declaration" when nodes == 1 && value is "" or "yes" or "no":
                        // Normalise the declaration to the actual encoding used by Save.
                        text.Write("<?xml version=\"1.0\" encoding=\"utf-8\"");
                        if (value.Length != 0) text.Write($" standalone=\"{value}\"");
                        text.Write("?>");
                        break;
                    case "Element":
                        if (++depth > MaxDepth) throw new XmlException($"XML exceeds depth {MaxDepth}.");
                        root = true;
                        namespaces.PushScope();
                        WriteElement(writer, namespaces, name ?? "", fields);
                        break;
                    case "End" when depth > 0:
                        writer.WriteEndElement();
                        namespaces.PopScope();
                        depth--;
                        break;
                    case "Text" when depth == 0:
                        writer.WriteWhitespace(value);
                        break;
                    case "Text":
                        writer.WriteString(value);
                        break;
                    case "Comment":
                        if (value != null && (value.Contains("--") || value.EndsWith('-')))
                            throw new XmlException("Invalid XML comment.");
                        writer.WriteComment(value);
                        break;
                    case "ProcessingInstruction":
                        if (value?.Contains("?>") == true || string.Equals(name, "xml", StringComparison.OrdinalIgnoreCase))
                            throw new XmlException("Invalid XML processing instruction.");
                        writer.WriteProcessingInstruction(name ?? "", value);
                        break;
                    default:
                        throw new XmlException($"Invalid XML event '{kind}'.");
                }
            }
            if (!root || depth != 0) throw new XmlException("Expected one complete root element.");
            writer.Flush();
            return text.ToString();
        }
        catch (Exception error) when (error is XmlException or ArgumentException or InvalidOperationException)
        {
            throw new BasicException(span, $"Cannot write XML: {error.Message}");
        }
    }

    private static void WriteElement(XmlWriter writer, XmlNamespaceManager namespaces, string name,
        Dictionary<string, string> attributes)
    {
        // Declarations apply to the element itself, even when they follow a prefixed attribute.
        foreach (var (key, value) in attributes)
        {
            if (key == "xmlns") namespaces.AddNamespace("", value);
            else if (key.StartsWith("xmlns:", StringComparison.Ordinal))
                namespaces.AddNamespace(XmlConvert.VerifyNCName(key[6..]), value);
        }
        var element = Resolve(name, namespaces, attribute: false);
        writer.WriteStartElement(element.Prefix, element.Local, element.Uri);
        foreach (var (key, value) in attributes)
        {
            var attr = Resolve(key, namespaces, attribute: true);
            writer.WriteAttributeString(attr.Prefix, attr.Local, attr.Uri, value);
        }
    }

    private static (string Prefix, string Local, string Uri) Resolve(string name, XmlNamespaceManager namespaces,
        bool attribute)
    {
        if (attribute && name == "xmlns") return ("", name, "http://www.w3.org/2000/xmlns/");
        int colon = name.IndexOf(':');
        if (colon < 0) return ("", XmlConvert.VerifyNCName(name), attribute ? "" : namespaces.DefaultNamespace);
        string prefix = XmlConvert.VerifyNCName(name[..colon]);
        string local = XmlConvert.VerifyNCName(name[(colon + 1)..]);
        string? uri = namespaces.LookupNamespace(prefix);
        if (string.IsNullOrEmpty(uri)) throw new XmlException($"Undeclared XML prefix '{prefix}'.");
        return (prefix, local, uri);
    }

    private static void CheckSize(int count, SourceSpan span)
    {
        if (count > MaxNodes) throw new BasicException(span, $"XML exceeds {MaxNodes} nodes and attributes.");
    }

    private sealed class LimitedWriter : StringWriter
    {
        private void Check(int length)
        {
            if (length > MaxCharacters - GetStringBuilder().Length)
                throw new XmlException($"XML exceeds {MaxCharacters} characters.");
        }

        public override void Write(char value) { Check(1); base.Write(value); }
        public override void Write(string? value) { Check(value?.Length ?? 0); base.Write(value); }
        public override void Write(char[] buffer, int index, int count) { Check(count); base.Write(buffer, index, count); }
        public override void Write(ReadOnlySpan<char> buffer) { Check(buffer.Length); base.Write(buffer); }
    }
}
