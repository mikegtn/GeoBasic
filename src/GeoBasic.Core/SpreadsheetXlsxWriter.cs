using System.Globalization;
using System.Xml.Linq;

namespace GeoBasic.Core;

internal static partial class SpreadsheetWorkbookWriter
{
    private static void UpdateXlsx(SpreadsheetWorkbookReader reader, Dictionary<string, Change[]> changes,
        Dictionary<string, XDocument> replacements, HashSet<string> removed)
    {
        var main = reader.Relationships("").Values.SingleOrDefault(item => item.Type.EndsWith("/officeDocument", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The workbook relationship was not found.");
        string workbookPath = SpreadsheetWorkbookReader.PartPath("", main);
        var workbook = reader.ReadPart(workbookPath);
        var root = workbook.Root ?? throw new InvalidOperationException("The XLSX workbook is empty.");
        XNamespace ns = root.Name.Namespace;
        var relationships = reader.Relationships(workbookPath);
        bool sharedStringsChanged = false;
        bool formulaLayoutChanged = false;
        foreach (var sheet in root.Element(ns + "sheets")?.Elements(ns + "sheet") ?? [])
        {
            string name = (string?)sheet.Attribute("name") ?? "";
            if (!changes.Remove(name, out var edits)) continue;
            string id = sheet.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == "id")?.Value
                ?? throw new InvalidOperationException("A workbook sheet relationship ID is missing.");
            if (!relationships.TryGetValue(id, out var relationship) ||
                !relationship.Type.EndsWith("/worksheet", StringComparison.Ordinal))
                throw new InvalidOperationException($"Worksheet '{name}' was not found in the workbook package.");
            string path = SpreadsheetWorkbookReader.PartPath(workbookPath, relationship);
            var document = reader.ReadPart(path);
            sharedStringsChanged |= UpdateWorksheet(document, edits, ns, ref formulaLayoutChanged);
            replacements.Add(path, document);
        }
        if (changes.Count > 0) throw new InvalidOperationException("A changed sheet was not found in the workbook package.");

        // The optional total reference count becomes stale when a shared-string
        // cell is replaced with inline text. Keep all original string entries.
        if (sharedStringsChanged && relationships.Values.SingleOrDefault(item =>
                item.Type.EndsWith("/sharedStrings", StringComparison.Ordinal)) is { } shared)
        {
            string path = SpreadsheetWorkbookReader.PartPath(workbookPath, shared);
            var document = reader.ReadPart(path);
            if (document.Root?.Attribute("count") is { } count)
            {
                count.Remove();
                replacements.Add(path, document);
            }
        }
        // Changed formulas invalidate the optional calculation chain.
        if (formulaLayoutChanged && relationships.Values.SingleOrDefault(item =>
                item.Type.EndsWith("/calcChain", StringComparison.Ordinal)) is { } chain)
        {
            string path = SpreadsheetWorkbookReader.PartPath(workbookPath, chain);
            removed.Add(path);
            string directory = workbookPath.Contains('/') ? workbookPath[..(workbookPath.LastIndexOf('/') + 1)] : "";
            string relationshipPath = directory + "_rels/" + workbookPath[(workbookPath.LastIndexOf('/') + 1)..] + ".rels";
            var relationDocument = reader.ReadPart(relationshipPath);
            relationDocument.Root?.Elements(RelationshipsNamespace + "Relationship")
                .Where(element => (string?)element.Attribute("Id") == chain.Id).Remove();
            replacements.Add(relationshipPath, relationDocument);
            var contentTypes = reader.ReadPart("[Content_Types].xml");
            contentTypes.Root?.Elements(ContentTypesNamespace + "Override")
                .Where(element => (string?)element.Attribute("PartName") == "/" + path).Remove();
            replacements.Add("[Content_Types].xml", contentTypes);
        }
        var calculation = root.Element(ns + "calcPr");
        if (calculation is null)
        {
            calculation = new XElement(ns + "calcPr");
            var later = root.Elements().FirstOrDefault(element => element.Name.LocalName is
                "oleSize" or "customWorkbookViews" or "pivotCaches" or "smartTagPr" or "smartTagTypes" or
                "webPublishing" or "fileRecoveryPr" or "webPublishObjects" or "extLst");
            if (later is null) root.Add(calculation);
            else later.AddBeforeSelf(calculation);
        }
        calculation.SetAttributeValue("fullCalcOnLoad", "1");
        calculation.SetAttributeValue("forceFullCalc", "1");
        replacements.Add(workbookPath, workbook);
    }

    private static bool UpdateWorksheet(XDocument document, Change[] edits, XNamespace ns, ref bool formulaLayoutChanged)
    {
        var worksheet = document.Root ?? throw new InvalidOperationException("The worksheet is empty.");
        if (worksheet.Element(ns + "sheetProtection") is not null)
            throw new InvalidOperationException("A protected XLSX worksheet cannot be edited.");
        var data = worksheet.Element(ns + "sheetData") ?? throw new InvalidOperationException("The XLSX worksheet has no sheetData element.");
        if (data.Descendants(ns + "f").Any(formula => (string?)formula.Attribute("t") is "shared" or "array" or "dataTable"))
            throw new InvalidOperationException("Editing XLSX worksheets with shared, array or data-table formulas is unsupported.");
        var merged = (worksheet.Element(ns + "mergeCells")?.Elements(ns + "mergeCell") ?? [])
            .Select(element => ReadRange((string?)element.Attribute("ref") ?? "")).ToArray();
        foreach (var edit in edits)
            if (merged.Any(range => InRange(edit, range)))
                throw new InvalidOperationException("A merged XLSX cell cannot be edited.");

        var rows = new SortedDictionary<int, XElement>();
        int lastRow = 0;
        foreach (var row in data.Elements(ns + "row"))
        {
            string? reference = (string?)row.Attribute("r");
            string? firstAddress = row.Elements(ns + "c").Select(cell => (string?)cell.Attribute("r"))
                .FirstOrDefault(address => address is not null);
            int index = reference is not null ? ReadPositive(reference, SpreadsheetCoordinates.MaxRows) :
                firstAddress is not null ? SpreadsheetCoordinates.ParseAddress(firstAddress).Row : lastRow + 1;
            if (index <= lastRow) throw new InvalidOperationException("XLSX worksheet rows are not ordered uniquely.");
            row.SetAttributeValue("r", index);
            rows.Add(index, row);
            // Explicit coordinates preserve positions when the file previously
            // identified rows or cells by their position alone.
            IndexXlsxCells(row, index, ns);
            lastRow = index;
        }

        bool sharedStringsChanged = false;
        var originalRows = rows.ToArray();
        int nextRow = 0;
        foreach (var group in edits.GroupBy(edit => edit.Row))
        {
            int rowIndex = group.Key;
            while (nextRow < originalRows.Length && originalRows[nextRow].Key <= rowIndex) nextRow++;
            if (!rows.TryGetValue(rowIndex, out var row))
            {
                row = new XElement(ns + "row", new XAttribute("r", rowIndex));
                if (nextRow < originalRows.Length) originalRows[nextRow].Value.AddBeforeSelf(row);
                else data.Add(row);
            }
            row.Attribute("spans")?.Remove();
            var cells = IndexXlsxCells(row, rowIndex, ns);
            var originals = cells.ToArray();
            int nextColumn = 0;
            foreach (var edit in group)
            {
                while (nextColumn < originals.Length && originals[nextColumn].Key <= edit.Column) nextColumn++;
                if (!cells.TryGetValue(edit.Column, out var cell))
                {
                    if (edit.After is null) continue;
                    cell = new XElement(ns + "c", new XAttribute("r", SpreadsheetCoordinates.Address(rowIndex, edit.Column)));
                    if (nextColumn < originals.Length) originals[nextColumn].Value.AddBeforeSelf(cell);
                    else if (row.Elements().FirstOrDefault(element => element.Name != ns + "c") is { } trailing)
                        trailing.AddBeforeSelf(cell);
                    else row.Add(cell);
                }
                if ((string?)cell.Attribute("t") == "s") sharedStringsChanged = true;
                if (edit.Before?.Formula != edit.After?.Formula) formulaLayoutChanged = true;
                SetXlsxCell(cell, edit, ns);
            }
        }
        if (worksheet.Element(ns + "dimension") is { } dimension)
        {
            var old = ReadRange((string?)dimension.Attribute("ref") ?? "A1");
            var added = edits.Where(edit => edit.After is not null).ToArray();
            if (added.Length > 0)
            {
                string first = SpreadsheetCoordinates.Address(Math.Min(old.FirstRow, added.Min(edit => edit.Row)),
                    Math.Min(old.FirstColumn, added.Min(edit => edit.Column)));
                string last = SpreadsheetCoordinates.Address(Math.Max(old.LastRow, added.Max(edit => edit.Row)),
                    Math.Max(old.LastColumn, added.Max(edit => edit.Column)));
                dimension.SetAttributeValue("ref", first == last ? first : first + ":" + last);
            }
        }
        return sharedStringsChanged;
    }

    private static SortedDictionary<int, XElement> IndexXlsxCells(XElement row, int rowIndex, XNamespace ns)
    {
        var indexed = new SortedDictionary<int, XElement>();
        int lastColumn = 0;
        foreach (var cell in row.Elements(ns + "c"))
        {
            int column = lastColumn + 1;
            if ((string?)cell.Attribute("r") is { } address)
            {
                var coordinate = SpreadsheetCoordinates.ParseAddress(address);
                if (coordinate.Row != rowIndex)
                    throw new InvalidOperationException("An XLSX cell is outside its worksheet row.");
                column = coordinate.Column;
            }
            if (column <= lastColumn || column > SpreadsheetCoordinates.MaxColumns)
                throw new InvalidOperationException("XLSX worksheet cells are not ordered uniquely.");
            cell.SetAttributeValue("r", SpreadsheetCoordinates.Address(rowIndex, column));
            indexed.Add(column, cell);
            lastColumn = column;
        }
        return indexed;
    }

    private static void SetXlsxCell(XElement cell, Change edit, XNamespace ns)
    {
        var value = edit.After;
        XElement? formula = cell.Element(ns + "f");
        if (formula is not null && edit.Before?.Formula == value?.Formula && value?.Formula is not null)
            formula = new XElement(formula);
        else if (value?.Formula is string expression)
            formula = new XElement(ns + "f", NormalizeFormula(expression, false));
        else formula = null;

        cell.Elements().Where(element => element.Name == ns + "f" || element.Name == ns + "v" || element.Name == ns + "is").Remove();
        cell.Attribute("t")?.Remove();
        if (value is null) return; // Keep formatting and metadata on a deleted cell.
        if (formula is not null) cell.AddFirst(formula);
        XElement? content;
        object? scalar = value.Value.Value;
        switch (value.Kind)
        {
            case "Null":
                if (formula is null) cell.SetAttributeValue("t", "n");
                content = formula is null ? new XElement(ns + "v") : null;
                break;
            case "String":
                if (formula is null)
                {
                    cell.SetAttributeValue("t", "inlineStr");
                    content = new XElement(ns + "is", new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"),
                        SpreadsheetWorkbookReader.EncodeXlsxString((string)scalar!)));
                }
                else
                {
                    cell.SetAttributeValue("t", "str");
                    content = new XElement(ns + "v", SpreadsheetWorkbookReader.EncodeXlsxString((string)scalar!));
                }
                break;
            case "Integer":
            case "Double":
                content = new XElement(ns + "v", FormatScalar(value));
                break;
            case "Boolean":
                cell.SetAttributeValue("t", "b");
                content = new XElement(ns + "v", scalar is true ? "1" : "0");
                break;
            case "DateTime":
                cell.SetAttributeValue("t", "d");
                content = new XElement(ns + "v", FormatScalar(value));
                break;
            case "Error":
                cell.SetAttributeValue("t", "e");
                content = new XElement(ns + "v", FormatScalar(value));
                break;
            default: throw new InvalidOperationException($"XLSX cannot store a cell of kind '{value.Kind}'.");
        }
        if (content is not null)
        {
            if (formula is not null) formula.AddAfterSelf(content);
            else cell.AddFirst(content);
        }
    }

    private static (int FirstRow, int FirstColumn, int LastRow, int LastColumn) ReadRange(string range)
    {
        var parts = range.Replace("$", "", StringComparison.Ordinal).Split(':');
        if (parts.Length > 2) throw new InvalidOperationException("Invalid spreadsheet cell range.");
        var first = SpreadsheetCoordinates.ParseAddress(parts[0]);
        var last = SpreadsheetCoordinates.ParseAddress(parts[^1]);
        return (first.Row, first.Column, last.Row, last.Column);
    }

    private static bool InRange(Change edit, (int FirstRow, int FirstColumn, int LastRow, int LastColumn) range) =>
        edit.Row >= range.FirstRow && edit.Row <= range.LastRow &&
        edit.Column >= range.FirstColumn && edit.Column <= range.LastColumn;

    private static int ReadPositive(string text, int maximum) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= 1 && value <= maximum
            ? value : throw new InvalidOperationException("Invalid worksheet coordinate.");
}
