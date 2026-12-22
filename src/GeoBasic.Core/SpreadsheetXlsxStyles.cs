using System.Xml.Linq;

namespace GeoBasic.Core;

internal static partial class SpreadsheetWorkbookWriter
{
    private sealed class XlsxStyles(XDocument document)
    {
        internal XDocument Document { get; } = document;
        private XElement Root => Document.Root!;
        private XNamespace Ns => Root.Name.Namespace;
        private readonly Dictionary<string, Dictionary<string, int>> cached = new(StringComparer.Ordinal);

        internal static XDocument Empty(XNamespace ns) => new(new XElement(ns + "styleSheet",
            new XElement(ns + "fonts", new XAttribute("count", 1), new XElement(ns + "font",
                new XElement(ns + "sz", new XAttribute("val", 11)), new XElement(ns + "name", new XAttribute("val", "Calibri")))),
            new XElement(ns + "fills", new XAttribute("count", 2),
                new XElement(ns + "fill", new XElement(ns + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(ns + "fill", new XElement(ns + "patternFill", new XAttribute("patternType", "gray125")))),
            new XElement(ns + "borders", new XAttribute("count", 1), new XElement(ns + "border",
                new XElement(ns + "left"), new XElement(ns + "right"), new XElement(ns + "top"),
                new XElement(ns + "bottom"), new XElement(ns + "diagonal"))),
            new XElement(ns + "cellStyleXfs", new XAttribute("count", 1), BaseXf(ns)),
            new XElement(ns + "cellXfs", new XAttribute("count", 1), BaseXf(ns, true)),
            new XElement(ns + "cellStyles", new XAttribute("count", 1), new XElement(ns + "cellStyle",
                new XAttribute("name", "Normal"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0)))));

        private static XElement BaseXf(XNamespace ns, bool cell = false) => new(ns + "xf",
            new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0),
            new XAttribute("borderId", 0), cell ? new XAttribute("xfId", 0) : null);

        private XElement Collection(string name) => Root.Element(Ns + name)
            ?? throw new InvalidOperationException($"The workbook style collection '{name}' is missing.");

        private XElement Indexed(string collection, string? index)
        {
            var items = Collection(collection).Elements();
            if (!int.TryParse(index ?? "0", out int number) || number < 0 || items.ElementAtOrDefault(number) is not { } source)
                throw new InvalidOperationException("A cell refers to an invalid XLSX style.");
            return new XElement(source);
        }

        private static int AddUnique(XElement collection, XElement item)
        {
            int index = 0;
            foreach (var existing in collection.Elements())
            {
                if (XNode.DeepEquals(existing, item)) return index;
                index++;
            }
            if (index >= 65_490) throw new InvalidOperationException("Workbook style count exceeds the supported limit.");
            collection.Add(item);
            collection.SetAttributeValue("count", index + 1);
            return index;
        }

        internal void Apply(XElement cell, IReadOnlyDictionary<string, string> options, string inherited)
        {
            string source = (string?)cell.Attribute("s") ?? inherited;
            string key = string.Join("|", options.OrderBy(item => item.Key).Select(item => item.Key + "=" + item.Value.Length + ":" + item.Value));
            if (!cached.TryGetValue(source, out var lookup))
                cached.Add(source, lookup = new(StringComparer.Ordinal));
            if (!lookup.TryGetValue(key, out int id))
            {
                id = Compose(source, options);
                lookup.Add(key, id);
            }
            cell.SetAttributeValue("s", id);
        }

        private int Compose(string source, IReadOnlyDictionary<string, string> options)
        {
            var xf = Indexed("cellXfs", source);
            if (options.Keys.Any(key => key.StartsWith("font", StringComparison.Ordinal) || key is "bold" or "italic" or "underline"))
            {
                var font = Indexed("fonts", (string?)xf.Attribute("fontId"));
                foreach (var (key, value) in options)
                {
                    string? property = key switch
                    {
                        "bold" => "b", "italic" => "i", "underline" => "u", "fontname" => "name",
                        "fontsize" => "sz", "fontcolor" => "color", _ => null
                    };
                    if (property is null) continue;
                    font.Elements(Ns + property).Remove();
                    font.Add(key switch
                    {
                        "bold" or "italic" or "underline" when value == "true" => new XElement(Ns + property),
                        "bold" or "italic" or "underline" => new XElement(Ns + property, new XAttribute("val", key == "underline" ? "none" : "0")),
                        "fontcolor" => new XElement(Ns + property, new XAttribute("rgb", "FF" + value[1..])),
                        _ => new XElement(Ns + property, new XAttribute("val", value))
                    });
                    if (key == "fontname") font.Elements(Ns + "scheme").Remove();
                }
                xf.SetAttributeValue("fontId", AddUnique(Collection("fonts"), font));
                xf.SetAttributeValue("applyFont", "1");
            }
            if (options.TryGetValue("fillcolor", out string? fill))
            {
                var newFill = new XElement(Ns + "fill", new XElement(Ns + "patternFill", new XAttribute("patternType", "solid"),
                    new XElement(Ns + "fgColor", new XAttribute("rgb", "FF" + fill[1..])),
                    new XElement(Ns + "bgColor", new XAttribute("indexed", 64))));
                xf.SetAttributeValue("fillId", AddUnique(Collection("fills"), newFill));
                xf.SetAttributeValue("applyFill", "1");
            }
            if (options.TryGetValue("numberformat", out string? numberFormat))
            {
                xf.SetAttributeValue("numFmtId", numberFormat switch
                {
                    "integer" => 1, "decimal" => 2, "percent" => 10, "date" => 14, "time" => 21, _ => 0
                });
                xf.SetAttributeValue("applyNumberFormat", "1");
            }
            if (options.Keys.Any(key => key is "horizontalalignment" or "verticalalignment" or "wraptext"))
            {
                var alignment = xf.Element(Ns + "alignment");
                if (alignment is null)
                {
                    alignment = new XElement(Ns + "alignment");
                    xf.AddFirst(alignment);
                }
                foreach (var (key, value) in options)
                {
                    if (key == "horizontalalignment") alignment.SetAttributeValue("horizontal", value);
                    if (key == "verticalalignment") alignment.SetAttributeValue("vertical", value);
                    if (key == "wraptext") alignment.SetAttributeValue("wrapText", value == "true" ? "1" : "0");
                }
                xf.SetAttributeValue("applyAlignment", "1");
            }
            return AddUnique(Collection("cellXfs"), xf);
        }
    }
}
