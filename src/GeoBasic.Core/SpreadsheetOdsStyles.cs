using System.Xml.Linq;

namespace GeoBasic.Core;

internal static partial class SpreadsheetWorkbookWriter
{
    private sealed class OdfStyles
    {
        private static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
        private static readonly XNamespace Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
        private static readonly XNamespace Number = "urn:oasis:names:tc:opendocument:xmlns:datastyle:1.0";
        private readonly XElement automatic;
        private readonly Dictionary<string, XElement> sourceStyles;
        private readonly HashSet<string> names;
        private readonly Dictionary<string, string> cache = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> numbers = new(StringComparer.Ordinal);
        private int serial;

        internal OdfStyles(XElement root, XDocument? common)
        {
            automatic = root.Element(Office + "automatic-styles") ?? new XElement(Office + "automatic-styles");
            if (automatic.Parent is null)
                root.Element(Office + "body")!.AddBeforeSelf(automatic);
            names = automatic.Elements().Concat(common?.Descendants() ?? [])
                .Select(element => (string?)element.Attribute(Style + "name")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            sourceStyles = automatic.Elements(Style + "style")
                .Where(element => (string?)element.Attribute(Style + "family") == "table-cell")
                .ToDictionary(element => (string)element.Attribute(Style + "name")!, StringComparer.Ordinal);
        }

        private string NewName(string prefix)
        {
            string name;
            do { name = prefix + ++serial; } while (!names.Add(name));
            return name;
        }

        private static XElement Property(XElement style, string type)
        {
            var element = style.Element(Style + type);
            if (element is not null) return element;
            element = new XElement(Style + type);
            style.Add(element);
            return element;
        }

        internal void Apply(XElement cell, IReadOnlyDictionary<string, string> options, string source)
        {
            source = (string?)cell.Attribute(Table + "style-name") ?? source;
            string key = source.Length + ":" + source + "|" + string.Join("|", options.OrderBy(item => item.Key).Select(item => item.Key + "=" + item.Value.Length + ":" + item.Value));
            if (!cache.TryGetValue(key, out string? name))
            {
                var style = sourceStyles.TryGetValue(source, out var existing) ? new XElement(existing) :
                    new XElement(Style + "style", new XAttribute(Style + "family", "table-cell"),
                        source.Length == 0 ? null : new XAttribute(Style + "parent-style-name", source));
                name = NewName("GeoBasicCell");
                style.SetAttributeValue(Style + "name", name);
                foreach (var (option, value) in options)
                {
                    switch (option)
                    {
                        case "bold":
                            Property(style, "text-properties").SetAttributeValue(Fo + "font-weight", value == "true" ? "bold" : "normal");
                            break;
                        case "italic":
                            Property(style, "text-properties").SetAttributeValue(Fo + "font-style", value == "true" ? "italic" : "normal");
                            break;
                        case "underline":
                            var text = Property(style, "text-properties");
                            text.SetAttributeValue(Style + "text-underline-style", value == "true" ? "solid" : "none");
                            text.SetAttributeValue(Style + "text-underline-type", value == "true" ? "single" : "none");
                            break;
                        case "fontname":
                            var font = Property(style, "text-properties");
                            font.SetAttributeValue(Style + "font-name", null);
                            font.SetAttributeValue(Fo + "font-family", value);
                            break;
                        case "fontsize":
                            Property(style, "text-properties").SetAttributeValue(Fo + "font-size", value + "pt");
                            break;
                        case "fontcolor":
                            Property(style, "text-properties").SetAttributeValue(Fo + "color", value);
                            break;
                        case "fillcolor":
                            Property(style, "table-cell-properties").SetAttributeValue(Fo + "background-color", value);
                            break;
                        case "horizontalalignment":
                            Property(style, "table-cell-properties").SetAttributeValue(Style + "text-align-source", value == "general" ? "value-type" : "fix");
                            Property(style, "paragraph-properties").SetAttributeValue(Fo + "text-align", value == "general" ? "start" : value);
                            break;
                        case "verticalalignment":
                            Property(style, "table-cell-properties").SetAttributeValue(Style + "vertical-align", value == "center" ? "middle" : value);
                            break;
                        case "wraptext":
                            Property(style, "table-cell-properties").SetAttributeValue(Fo + "wrap-option", value == "true" ? "wrap" : "no-wrap");
                            break;
                        case "numberformat":
                            style.SetAttributeValue(Style + "data-style-name", NumberStyle(value));
                            break;
                    }
                }
                // The style property elements are ordered in the ODF schema.
                var properties = style.Elements().Where(item => item.Name.Namespace == Style).ToArray();
                var ordered = properties.OrderBy(item => item.Name.LocalName switch
                {
                    "table-cell-properties" => 0, "paragraph-properties" => 1, "text-properties" => 2, _ => 3
                }).ToArray();
                foreach (var property in properties) property.Remove();
                style.Add(ordered);
                automatic.Add(style);
                sourceStyles[name] = style;
                cache.Add(key, name);
            }
            cell.SetAttributeValue(Table + "style-name", name);
        }

        private string NumberStyle(string value)
        {
            if (numbers.TryGetValue(value, out string? name)) return name;
            name = NewName("GeoBasicNumber");
            string type = value switch { "percent" => "percentage-style", "date" => "date-style", "time" => "time-style", _ => "number-style" };
            var style = new XElement(Number + type, new XAttribute(Style + "name", name));
            XElement Component(string component) => new(Number + component, new XAttribute(Number + "style", "long"));
            XElement Separator(string text) => new(Number + "text", text);
            if (value == "date")
                style.Add(Component("year"), Separator("-"), Component("month"), Separator("-"), Component("day"));
            else if (value == "time")
                style.Add(Component("hours"), Separator(":"), Component("minutes"), Separator(":"), Component("seconds"));
            else
            {
                var number = new XElement(Number + "number", new XAttribute(Number + "min-integer-digits", 1));
                if (value != "general") number.SetAttributeValue(Number + "decimal-places", value is "decimal" or "percent" ? 2 : 0);
                style.Add(number);
                if (value == "percent") style.Add(Separator("%"));
            }
            automatic.Add(style);
            numbers.Add(value, name);
            return name;
        }
    }
}
