using System.Data.Common;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace GeoBasic.Core;

internal sealed record SpreadsheetSource(string Path, int HeaderRow, int TitleColumn)
{
    internal static SpreadsheetSource Parse(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        int equals = source.IndexOf('=');
        if (equals < 0 || !source[..equals].Trim().Equals("Data Source", StringComparison.OrdinalIgnoreCase))
            return new(source, 1, 1);
        var options = new DbConnectionStringBuilder { ConnectionString = source };
        foreach (string key in options.Keys)
            if (!key.Equals("Data Source", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("Header Row", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("Title Column", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Unknown spreadsheet connection option '{key}'.");
        string path = Convert.ToString(options["Data Source"], CultureInfo.InvariantCulture) ?? "";
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        int header = 1;
        if (options.TryGetValue("Header Row", out object? row) &&
            (!int.TryParse(Convert.ToString(row, CultureInfo.InvariantCulture), NumberStyles.None,
                CultureInfo.InvariantCulture, out header) || header is < 1 or > SpreadsheetCoordinates.MaxRows))
            throw new InvalidOperationException("Spreadsheet Header Row must be a valid positive row number.");
        int title = 1;
        if (options.TryGetValue("Title Column", out object? column))
        {
            string name = Convert.ToString(column, CultureInfo.InvariantCulture) ?? "";
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out title))
                title = SpreadsheetCoordinates.ColumnNumber(name);
            if (title is < 1 or > SpreadsheetCoordinates.MaxColumns)
                throw new InvalidOperationException("Spreadsheet Title Column must be a valid column letter or number.");
        }
        return new(path, header, title);
    }
}

internal static class SpreadsheetCoordinates
{
    internal const int MaxRows = 1_048_576;
    internal const int MaxColumns = 16_384;

    internal static int ColumnNumber(string letters)
    {
        int column = 0;
        foreach (char character in letters.ToUpperInvariant())
        {
            if (character is < 'A' or > 'Z' || column > MaxColumns / 26)
                throw new InvalidOperationException($"Invalid spreadsheet column '{letters}'.");
            column = column * 26 + character - 'A' + 1;
        }
        if (column is < 1 or > MaxColumns)
            throw new InvalidOperationException($"Invalid spreadsheet column '{letters}'.");
        return column;
    }

    internal static string ColumnName(int column)
    {
        var letters = new Stack<char>();
        while (column > 0)
        {
            column--;
            letters.Push((char)('A' + column % 26));
            column /= 26;
        }
        return new string(letters.ToArray());
    }

    internal static (int Row, int Column) ParseAddress(string address)
    {
        int letters = 0;
        while (letters < address.Length && char.IsAsciiLetter(address[letters])) letters++;
        int column = ColumnNumber(address[..letters]);
        if (!int.TryParse(address.AsSpan(letters), NumberStyles.None, CultureInfo.InvariantCulture, out int row) ||
            row is < 1 or > MaxRows)
            throw new InvalidOperationException($"Invalid spreadsheet cell address '{address}'.");
        return (row, column);
    }

    internal static string Address(int row, int column) => ColumnName(column) + row.ToString(CultureInfo.InvariantCulture);
}

internal sealed record SpreadsheetValue(DatabaseValue Value, string Kind, string? Formula = null);
internal sealed record SpreadsheetCell(int Row, int Column, SpreadsheetValue Value);
internal sealed record SpreadsheetSheet(string Name, IReadOnlyList<SpreadsheetCell> Cells);

internal sealed class SpreadsheetWorkbookReader
{
    private const int MaxCells = 500_000;
    private const int MaxCellText = 1_048_576;
    private const long MaxDocumentBytes = 64L * 1024 * 1024;
    private const long MaxWorkbookXmlBytes = 128L * 1024 * 1024;
    private const long MaxWorkbookTextCharacters = 32L * 1024 * 1024;
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace OdfOffice = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace OdfTable = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace OdfText = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    internal static readonly XNamespace ExplicitNullNamespace = "urn:geobasic:spreadsheet:1";
    internal static readonly XNamespace OdfCalcExt = "urn:org:documentfoundation:names:experimental:calc:xmlns:calcext:1.0";
    private static readonly Regex XlsxEscapedCharacter = new(@"_x([0-9a-fA-F]{4})_", RegexOptions.CultureInvariant);
    private static readonly Regex XlsxLiteralEscape = new(@"_(?=x[0-9a-fA-F]{4}_)", RegexOptions.CultureInvariant);

    private readonly ZipArchive archive;
    private long xmlBytes;
    private long cellCount;
    private long textCharacters;

    internal SpreadsheetWorkbookReader(ZipArchive archive) => this.archive = archive;

    internal static IReadOnlyList<SpreadsheetSheet> Read(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".xlsx" or ".ods"))
            throw new InvalidOperationException("The Spreadsheet database driver requires an .xlsx or .ods workbook.");
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        var reader = new SpreadsheetWorkbookReader(archive);
        var sheets = extension == ".xlsx" ? reader.ReadXlsx() : reader.ReadOds();
        if (sheets.Count == 0)
            throw new InvalidOperationException("The workbook contains no spreadsheet worksheets.");
        return sheets;
    }

    internal XDocument ReadPart(string path)
    {
        var part = archive.GetEntry(path) ?? throw new InvalidOperationException($"Workbook part '{path}' was not found.");
        if (part.Length > MaxDocumentBytes || part.Length > MaxWorkbookXmlBytes - xmlBytes)
            throw new InvalidOperationException("Workbook XML exceeds the spreadsheet driver's size limit.");
        xmlBytes += part.Length;
        using var stream = part.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxDocumentBytes
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    internal sealed record Relationship(string Id, string Type, string Target, bool External);

    internal Dictionary<string, Relationship> Relationships(string part)
    {
        string directory = part.Contains('/') ? part[..(part.LastIndexOf('/') + 1)] : "";
        string fileName = part[(part.LastIndexOf('/') + 1)..];
        string relationships = directory + "_rels/" + fileName + ".rels";
        var elements = ReadPart(relationships).Root?.Elements(PackageRelationships + "Relationship") ?? [];
        return elements.Select(element => new Relationship(Required(element, "Id"), Required(element, "Type"),
            Required(element, "Target"), string.Equals((string?)element.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)))
            .ToDictionary(item => item.Id, StringComparer.Ordinal);
    }

    internal static string PartPath(string source, Relationship relationship)
    {
        // Resolve package-relative paths without extracting content or following external links.
        if (relationship.External || relationship.Target.Contains('\\') || relationship.Target.Contains(':') ||
            relationship.Target.Contains('?') || relationship.Target.Contains('#') || relationship.Target.StartsWith("//", StringComparison.Ordinal))
            throw new InvalidOperationException("A workbook relationship points outside the spreadsheet package.");
        string escapedSource = string.Join('/', source.Split('/').Select(Uri.EscapeDataString));
        var package = new Uri("https://geobasic.invalid/" + escapedSource);
        if (!Uri.TryCreate(package, relationship.Target, out Uri? target) || target.Host != package.Host)
            throw new InvalidOperationException("A workbook relationship points outside the spreadsheet package.");
        string path = Uri.UnescapeDataString(target.AbsolutePath).TrimStart('/');
        if (path.Length == 0 || path.Contains('\\') || path.Split('/').Any(segment => segment is "." or ".."))
            throw new InvalidOperationException("Invalid workbook relationship path.");
        return path;
    }

    private IReadOnlyList<SpreadsheetSheet> ReadXlsx()
    {
        var main = Relationships("").Values.SingleOrDefault(item => item.Type.EndsWith("/officeDocument", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The XLSX workbook relationship was not found.");
        string workbookPath = PartPath("", main);
        var workbook = ReadPart(workbookPath).Root ?? throw new InvalidOperationException("The XLSX workbook is empty.");
        XNamespace spreadsheet = workbook.Name.Namespace;
        if (workbook.Name.LocalName != "workbook" || spreadsheet.NamespaceName is not
            ("http://schemas.openxmlformats.org/spreadsheetml/2006/main" or "http://purl.oclc.org/ooxml/spreadsheetml/main"))
            throw new InvalidOperationException("The package does not contain an XLSX workbook.");
        var relationships = Relationships(workbookPath);
        var sharedPart = relationships.Values.SingleOrDefault(item => item.Type.EndsWith("/sharedStrings", StringComparison.Ordinal));
        string[] shared = sharedPart is null ? [] : (ReadPart(PartPath(workbookPath, sharedPart)).Root?.Elements(spreadsheet + "si") ?? [])
            .Select(element => RichXlsxText(element, spreadsheet)).ToArray();
        var result = new List<SpreadsheetSheet>();
        foreach (var sheet in workbook.Element(spreadsheet + "sheets")?.Elements(spreadsheet + "sheet") ?? [])
        {
            string id = sheet.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == "id")?.Value
                ?? throw new InvalidOperationException("A workbook sheet relationship ID is missing.");
            if (!relationships.TryGetValue(id, out Relationship? relationship))
                throw new InvalidOperationException($"Worksheet relationship '{id}' was not found.");
            if (!relationship.Type.EndsWith("/worksheet", StringComparison.Ordinal)) continue;
            var root = ReadPart(PartPath(workbookPath, relationship)).Root;
            var cells = new List<SpreadsheetCell>();
            int lastRow = 0;
            foreach (var row in root?.Element(spreadsheet + "sheetData")?.Elements(spreadsheet + "row") ?? [])
            {
                var entries = row.Elements(spreadsheet + "c").ToArray();
                string? rowReference = (string?)row.Attribute("r");
                string? firstAddress = entries.Select(cell => (string?)cell.Attribute("r")).FirstOrDefault(address => address is not null);
                int rowIndex = rowReference is not null ? PositiveCoordinate(rowReference, SpreadsheetCoordinates.MaxRows) :
                    firstAddress is not null ? SpreadsheetCoordinates.ParseAddress(firstAddress).Row : lastRow + 1;
                int lastColumn = 0;
                foreach (var entry in entries)
                {
                    int column = lastColumn + 1;
                    if ((string?)entry.Attribute("r") is string address)
                    {
                        var coordinate = SpreadsheetCoordinates.ParseAddress(address);
                        if (coordinate.Row != rowIndex)
                            throw new InvalidOperationException($"Cell '{address}' is outside its worksheet row.");
                        column = coordinate.Column;
                    }
                    lastColumn = column;
                    var value = XlsxValue(entry, spreadsheet, shared);
                    if (value is null) continue;
                    Reserve(value, 1);
                    CheckCoordinate(rowIndex, column);
                    cells.Add(new(rowIndex, column, value));
                }
                lastRow = rowIndex;
            }
            result.Add(new(Required(sheet, "name"), cells));
        }
        return result;
    }

    private static string RichXlsxText(XElement element, XNamespace spreadsheet) => string.Concat(element.Elements()
        .SelectMany(child => child.Name == spreadsheet + "t" ? new[] { child } :
        child.Name == spreadsheet + "r" ? child.Elements(spreadsheet + "t") : []).Select(node => DecodeXlsxString(node.Value)));

    internal static string EncodeXlsxString(string value) =>
        XlsxLiteralEscape.Replace(value, "_x005F_").Replace("\r", "_x000D_", StringComparison.Ordinal);

    private static string DecodeXlsxString(string value) =>
        XlsxEscapedCharacter.Replace(value, match => ((char)int.Parse(match.Groups[1].Value,
            NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());

    private static SpreadsheetValue? XlsxValue(XElement cell, XNamespace spreadsheet, string[] shared)
    {
        string? type = (string?)cell.Attribute("t");
        string? formula = cell.Element(spreadsheet + "f")?.Value;
        string? value = cell.Element(spreadsheet + "v")?.Value;
        if (type == "inlineStr" && cell.Element(spreadsheet + "is") is XElement text)
            return Scalar(RichXlsxText(text, spreadsheet), "String", formula);
        if (value is null || value.Length == 0 && type is not ("str" or "e"))
            return formula is not null || type == "n" && value == "" ? Scalar(null, "Null", formula) : null;
        return type switch
        {
            "s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index >= 0 && index < shared.Length
                ? Scalar(shared[index], "String", formula)
                : throw new InvalidOperationException("An XLSX cell has an invalid shared string index."),
            "b" => Scalar(ReadBoolean(value), "Boolean", formula),
            "str" => Scalar(DecodeXlsxString(value), "String", formula),
            "d" => Scalar(value, "DateTime", formula),
            "e" => Scalar(value, "Error", formula),
            null or "n" => Numeric(value, formula),
            _ => throw new InvalidOperationException($"Unsupported XLSX cell type '{type}'.")
        };
    }

    private IReadOnlyList<SpreadsheetSheet> ReadOds()
    {
        var spreadsheet = ReadPart("content.xml").Root?.Element(OdfOffice + "body")?.Element(OdfOffice + "spreadsheet")
            ?? throw new InvalidOperationException("The OpenDocument package does not contain a spreadsheet.");
        var result = new List<SpreadsheetSheet>();
        foreach (var sheet in spreadsheet.Elements(OdfTable + "table"))
        {
            var cells = new List<SpreadsheetCell>();
            long rowIndex = 1;
            foreach (var row in OdfRows(sheet))
            {
                long rowCount = Repetition(row, "number-rows-repeated");
                long columnIndex = 1;
                var populated = new List<(long Column, long Count, SpreadsheetValue Value)>();
                foreach (var cell in row.Elements().Where(child => child.Name == OdfTable + "table-cell" ||
                    child.Name == OdfTable + "covered-table-cell"))
                {
                    long count = Repetition(cell, "number-columns-repeated");
                    var value = cell.Name == OdfTable + "covered-table-cell" ? null : OdfValue(cell);
                    if (value is not null)
                    {
                        CheckCoordinate(checked(rowIndex + rowCount - 1), checked(columnIndex + count - 1));
                        Reserve(value, checked(rowCount * count));
                        populated.Add((columnIndex, count, value));
                    }
                    columnIndex = checked(columnIndex + count);
                }
                // ODS producers frequently encode vast trailing blank regions as
                // repeated rows and cells. Advance coordinates without expanding them.
                if (populated.Count > 0)
                    for (long r = rowIndex; r < rowIndex + rowCount; r++)
                        foreach (var item in populated)
                            for (long c = item.Column; c < item.Column + item.Count; c++)
                                cells.Add(new((int)r, (int)c, item.Value));
                rowIndex = checked(rowIndex + rowCount);
            }
            result.Add(new(Required(sheet, OdfTable + "name"), cells));
        }
        return result;
    }

    internal static IEnumerable<XElement> OdfRows(XElement container, int depth = 0)
    {
        if (depth > 64) throw new InvalidOperationException("OpenDocument row grouping exceeds the spreadsheet driver's limit.");
        foreach (var element in container.Elements())
        {
            if (element.Name == OdfTable + "table-row") yield return element;
            else if (element.Name == OdfTable + "table-row-group" || element.Name == OdfTable + "table-header-rows" ||
                element.Name == OdfTable + "table-rows")
                foreach (var row in OdfRows(element, depth + 1)) yield return row;
        }
    }

    internal static long Repetition(XElement element, string attribute)
    {
        string? value = (string?)element.Attribute(OdfTable + attribute);
        if (value is null) return 1;
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long count) || count < 1)
            throw new InvalidOperationException("Invalid OpenDocument row or column repetition.");
        return count;
    }

    private static SpreadsheetValue? OdfValue(XElement cell)
    {
        string? type = (string?)cell.Attribute(OdfOffice + "value-type");
        string? formula = (string?)cell.Attribute(OdfTable + "formula");
        if (type == "void" && (string?)cell.Attribute(ExplicitNullNamespace + "null") == "true")
            return Scalar(null, "Null", formula);
        if (type == "string" && (string?)cell.Attribute(OdfCalcExt + "value-type") == "error")
            type = "error";
        string? value = type switch
        {
            "float" or "currency" or "percentage" => (string?)cell.Attribute(OdfOffice + "value"),
            "boolean" => (string?)cell.Attribute(OdfOffice + "boolean-value"),
            "date" => (string?)cell.Attribute(OdfOffice + "date-value"),
            "time" => (string?)cell.Attribute(OdfOffice + "time-value"),
            "string" or "error" => (string?)cell.Attribute(OdfOffice + "string-value") ?? OdfCellText(cell),
            null or "void" => formula is null ? OdfCellText(cell) : null,
            _ => throw new InvalidOperationException($"Unsupported OpenDocument cell type '{type}'.")
        };
        if (value is null || value.Length == 0 && type is null or "void")
            return formula is null ? null : Scalar(null, "Null", formula);
        return type switch
        {
            "float" or "currency" or "percentage" => Numeric(value, formula),
            "boolean" => Scalar(ReadBoolean(value), "Boolean", formula),
            "date" => Scalar(value, "DateTime", formula),
            "time" => Scalar(value, "Duration", formula),
            "error" => Scalar(value, "Error", formula),
            _ => Scalar(value, "String", formula)
        };
    }

    private static string? OdfCellText(XElement cell)
    {
        var paragraphs = cell.Elements(OdfText + "p").ToArray();
        if (paragraphs.Length == 0) return (string?)cell.Attribute(OdfOffice + "value-type") == "string" ? "" : null;
        var output = new StringBuilder();
        for (int i = 0; i < paragraphs.Length; i++)
        {
            if (i > 0) output.Append('\n');
            AppendOdfText(paragraphs[i], output, 0);
        }
        return output.ToString();
    }

    private static void AppendOdfText(XElement element, StringBuilder output, int depth)
    {
        if (depth > 64) throw new InvalidOperationException("OpenDocument text nesting exceeds the spreadsheet driver's limit.");
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text: output.Append(text.Value); break;
                case XElement child when child.Name == OdfText + "s":
                    int count = (string?)child.Attribute(OdfText + "c") is string length ? PositiveCoordinate(length, MaxCellText) : 1;
                    if (count > MaxCellText - output.Length) throw new InvalidOperationException("A spreadsheet cell contains too much text.");
                    output.Append(' ', count);
                    break;
                case XElement child when child.Name == OdfText + "tab": output.Append('\t'); break;
                case XElement child when child.Name == OdfText + "line-break": output.Append('\n'); break;
                case XElement child when child.Name != OdfOffice + "annotation": AppendOdfText(child, output, depth + 1); break;
            }
            if (output.Length > MaxCellText) throw new InvalidOperationException("A spreadsheet cell contains too much text.");
        }
    }

    private static bool ReadBoolean(string value) => value switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => throw new InvalidOperationException($"Invalid spreadsheet Boolean value '{value}'.")
    };

    private static SpreadsheetValue Numeric(string text, string? formula)
    {
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
            return Scalar(integer, "Integer", formula);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
            return Scalar(number, "Double", formula);
        if (text is "NaN" or "INF" or "-INF" or "Infinity" or "-Infinity") return Scalar(text, "Error", formula);
        throw new InvalidOperationException($"Invalid spreadsheet numeric value '{text}'.");
    }

    private static SpreadsheetValue Scalar(object? value, string kind, string? formula) => new(new DatabaseValue(value), kind, formula);

    private void Reserve(SpreadsheetValue value, long count)
    {
        if (count > MaxCells - cellCount) throw new InvalidOperationException("The workbook contains too many populated cells.");
        int length = (value.Value.Value as string)?.Length ?? 0;
        int formulaLength = value.Formula?.Length ?? 0;
        if (length > MaxCellText || formulaLength > MaxCellText)
            throw new InvalidOperationException("A spreadsheet cell contains too much text.");
        long characters = ((long)length + formulaLength) * count;
        if (characters > MaxWorkbookTextCharacters - textCharacters)
            throw new InvalidOperationException("Workbook values exceed the spreadsheet driver's text size limit.");
        cellCount += count;
        textCharacters += characters;
    }

    private static int PositiveCoordinate(string text, int maximum) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= 1 && value <= maximum
            ? value : throw new InvalidOperationException("An invalid spreadsheet coordinate or text repetition was found.");

    private static void CheckCoordinate(long row, long column)
    {
        if (row is < 1 or > SpreadsheetCoordinates.MaxRows || column is < 1 or > SpreadsheetCoordinates.MaxColumns)
            throw new InvalidOperationException("A populated spreadsheet cell lies outside the driver's permitted coordinates.");
    }

    private static string Required(XElement element, XName attribute) => (string?)element.Attribute(attribute)
        ?? throw new InvalidOperationException($"A required workbook attribute '{attribute.LocalName}' is missing.");
}
