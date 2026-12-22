using System.Globalization;
using System.Xml;

namespace GeoBasic.Core;

internal sealed record SpreadsheetFormat(string Sheet, SpreadsheetRange Range, IReadOnlyDictionary<string, string> Options)
{
    internal static SpreadsheetFormat Create(string sheet, SpreadsheetRange range, IReadOnlyDictionary<string, string> options)
    {
        range.Validate();
        var canonical = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in options)
        {
            string name = key.Trim().ToLowerInvariant();
            string normalized = value.Trim();
            switch (name)
            {
                case "bold": case "italic": case "underline": case "wraptext":
                    if (!bool.TryParse(normalized, out bool flag)) throw Invalid(key, value);
                    normalized = flag ? "true" : "false";
                    break;
                case "fontname":
                    if (normalized.Length is < 1 or > 255) throw Invalid(key, value);
                    XmlConvert.VerifyXmlChars(normalized);
                    break;
                case "fontsize":
                    if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) ||
                        !(size >= 1 && size <= 409)) throw Invalid(key, value);
                    normalized = size.ToString("R", CultureInfo.InvariantCulture);
                    break;
                case "fontcolor": case "fillcolor":
                    if (normalized.Length != 7 || normalized[0] != '#' || !normalized.Skip(1).All(Uri.IsHexDigit))
                        throw Invalid(key, value);
                    normalized = normalized.ToUpperInvariant();
                    break;
                case "horizontalalignment":
                    normalized = normalized.ToLowerInvariant();
                    if (normalized is not ("left" or "center" or "right" or "general" or "justify")) throw Invalid(key, value);
                    break;
                case "verticalalignment":
                    normalized = normalized.ToLowerInvariant();
                    if (normalized is not ("top" or "center" or "bottom")) throw Invalid(key, value);
                    break;
                case "numberformat":
                    normalized = normalized.ToLowerInvariant();
                    if (normalized is not ("general" or "integer" or "decimal" or "percent" or "date" or "time")) throw Invalid(key, value);
                    break;
                default: throw new InvalidOperationException($"Unknown spreadsheet format option '{key}'.");
            }
            if (!canonical.TryAdd(name, normalized))
                throw new InvalidOperationException($"Duplicate spreadsheet format option '{key}'.");
        }
        if (range.Area > 500_000) throw new InvalidOperationException("Spreadsheet formatting range exceeds 500,000 cells.");
        return new(sheet, range, canonical);
    }

    private static InvalidOperationException Invalid(string key, string value) =>
        new($"Invalid spreadsheet format value '{value}' for '{key}'.");
}
