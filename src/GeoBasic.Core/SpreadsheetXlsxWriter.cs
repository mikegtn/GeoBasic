using System.Globalization;
using System.Xml.Linq;

namespace GeoBasic.Core;

internal static partial class SpreadsheetWorkbookWriter
{
    private static void UpdateXlsx(SpreadsheetWorkbookReader reader, Dictionary<string, SheetEdit> changes,
        Dictionary<string, XDocument> replacements, HashSet<string> removed, HashSet<string> parts)
    {
        var main = reader.Relationships("").Values.SingleOrDefault(item => item.Type.EndsWith("/officeDocument", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The workbook relationship was not found.");
        string workbookPath = SpreadsheetWorkbookReader.PartPath("", main);
        var workbook = reader.ReadPart(workbookPath);
        var root = workbook.Root ?? throw new InvalidOperationException("The XLSX workbook is empty.");
        XNamespace ns = root.Name.Namespace;
        var relationships = reader.Relationships(workbookPath);
        string directory = workbookPath.Contains('/') ? workbookPath[..(workbookPath.LastIndexOf('/') + 1)] : "";
        string relationshipPath = directory + "_rels/" + workbookPath[(workbookPath.LastIndexOf('/') + 1)..] + ".rels";
        var sheets = root.Element(ns + "sheets") ?? throw new InvalidOperationException("The workbook has no sheets collection.");
        var worksheetType = relationships.Values.FirstOrDefault(item => item.Type.EndsWith("/worksheet", StringComparison.Ordinal))?.Type
            ?? DocumentRelationships.NamespaceName + "/worksheet";
        XNamespace relationNs = sheets.Elements(ns + "sheet").FirstOrDefault()?.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "id")?.Name.Namespace ?? DocumentRelationships;
        XDocument RelationDocument()
        {
            if (!replacements.TryGetValue(relationshipPath, out var document))
                replacements.Add(relationshipPath, document = reader.ReadPart(relationshipPath));
            return document;
        }
        XDocument ContentTypes()
        {
            if (!replacements.TryGetValue("[Content_Types].xml", out var document))
                replacements.Add("[Content_Types].xml", document = reader.ReadPart("[Content_Types].xml"));
            return document;
        }
        string NewRelation(string type, string relativeTarget)
        {
            var relations = RelationDocument().Root!;
            var ids = relations.Elements(RelationshipsNamespace + "Relationship").Select(element => (string?)element.Attribute("Id")).ToHashSet();
            int number = 1;
            while (ids.Contains("rId" + number)) number++;
            string id = "rId" + number;
            AddRelationship(relations, id, type, relativeTarget);
            return id;
        }
        string NewPart(string prefix)
        {
            int number = 1;
            string path;
            do { path = prefix + number++ + ".xml"; } while (!parts.Add(directory + path));
            return path;
        }

        XlsxStyles? styles = null;
        if (changes.Values.Any(edit => edit.Changes.Any(change => change.Style is not null)))
        {
            string stylePath;
            XDocument styleDocument;
            if (relationships.Values.SingleOrDefault(item => item.Type.EndsWith("/styles", StringComparison.Ordinal)) is { } styleRelation)
            {
                stylePath = SpreadsheetWorkbookReader.PartPath(workbookPath, styleRelation);
                styleDocument = reader.ReadPart(stylePath);
            }
            else
            {
                string target = parts.Add(directory + "styles.xml") ? "styles.xml" : NewPart("styles");
                stylePath = directory + target;
                NewRelation(worksheetType[..^"worksheet".Length] + "styles", target);
                AddContentType(ContentTypes().Root!, stylePath, "styles+xml");
                styleDocument = XlsxStyles.Empty(ns);
            }
            styles = new XlsxStyles(styleDocument);
            replacements.Add(stylePath, styleDocument);
        }
        bool sharedStringsChanged = false;
        bool formulaLayoutChanged = false;
        foreach (var sheet in sheets.Elements(ns + "sheet").ToArray())
        {
            string name = (string?)sheet.Attribute("name") ?? "";
            if (!changes.Remove(name, out var edit)) continue;
            string id = sheet.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == "id")?.Value
                ?? throw new InvalidOperationException("A workbook sheet relationship ID is missing.");
            if (!relationships.TryGetValue(id, out var relationship) ||
                !relationship.Type.EndsWith("/worksheet", StringComparison.Ordinal))
                throw new InvalidOperationException($"Worksheet '{name}' was not found in the workbook package.");
            string path = SpreadsheetWorkbookReader.PartPath(workbookPath, relationship);
            var document = reader.ReadPart(path);
            sharedStringsChanged |= UpdateWorksheet(document, edit, ns, styles, ref formulaLayoutChanged);
            replacements.Add(path, document);
        }
        uint lastId = sheets.Elements(ns + "sheet").Select(sheet => (uint?)sheet.Attribute("sheetId") ?? 0).DefaultIfEmpty().Max();
        foreach (var (name, edit) in changes)
        {
            if (edit.Before is not null) throw new InvalidOperationException("A changed sheet was not found in the workbook package.");
            string target = NewPart("worksheets/sheet");
            string path = directory + target;
            string id = NewRelation(worksheetType, target);
            sheets.Add(new XElement(ns + "sheet", new XAttribute("name", name),
                new XAttribute("sheetId", checked(++lastId)), new XAttribute(relationNs + "id", id)));
            AddContentType(ContentTypes().Root!, path, "worksheet+xml");
            var document = EmptyXlsxSheet(ns);
            sharedStringsChanged |= UpdateWorksheet(document, edit, ns, styles, ref formulaLayoutChanged);
            replacements.Add(path, document);
        }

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
            RelationDocument().Root?.Elements(RelationshipsNamespace + "Relationship")
                .Where(element => (string?)element.Attribute("Id") == chain.Id).Remove();
            ContentTypes().Root?.Elements(ContentTypesNamespace + "Override")
                .Where(element => (string?)element.Attribute("PartName") == "/" + path).Remove();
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

    private static bool UpdateWorksheet(XDocument document, SheetEdit sheetEdit, XNamespace ns, XlsxStyles? styles, ref bool formulaLayoutChanged)
    {
        var worksheet = document.Root ?? throw new InvalidOperationException("The worksheet is empty.");
        if (worksheet.Element(ns + "sheetProtection") is not null)
            throw new InvalidOperationException("A protected XLSX worksheet cannot be edited.");
        var data = worksheet.Element(ns + "sheetData") ?? throw new InvalidOperationException("The XLSX worksheet has no sheetData element.");
        if (data.Descendants(ns + "f").Any(formula => (string?)formula.Attribute("t") == "dataTable"))
            throw new InvalidOperationException("Editing XLSX worksheets with data-table formulas is unsupported.");
        var edits = sheetEdit.Changes;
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

        // Expand native shared groups on an edited sheet. The reader has already
        // resolved each member against its anchor.
        var sharedCells = data.Descendants(ns + "f").Where(formula => (string?)formula.Attribute("t") == "shared")
            .Select(formula => formula.Parent!).ToArray();
        if (sharedCells.Length > 0)
        {
            var originalValues = sheetEdit.Before?.Cells.ToDictionary(cell => (cell.Row, cell.Column), cell => cell.Value) ?? [];
            var currentValues = sheetEdit.After.Cells.ToDictionary(cell => (cell.Row, cell.Column), cell => cell.Value);
            var mergedEdits = edits.ToDictionary(edit => (edit.Row, edit.Column));
            foreach (var cell in sharedCells)
            {
                var key = SpreadsheetCoordinates.ParseAddress((string)cell.Attribute("r")!);
                if (mergedEdits.TryGetValue(key, out var edit))
                    mergedEdits[key] = edit with { ContentChanged = true };
                else
                    mergedEdits.Add(key, new Change(key.Row, key.Column, originalValues.GetValueOrDefault(key), currentValues.GetValueOrDefault(key)));
            }
            formulaLayoutChanged = true;
            edits = Ordered(mergedEdits.Values);
        }
        var columns = (worksheet.Element(ns + "cols")?.Elements(ns + "col") ?? [])
            .Where(column => column.Attribute("style") is not null).ToArray();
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
            var trailing = row.Elements().FirstOrDefault(element => element.Name != ns + "c");
            int nextColumn = 0;
            foreach (var edit in group)
            {
                while (nextColumn < originals.Length && originals[nextColumn].Key <= edit.Column) nextColumn++;
                if (!cells.TryGetValue(edit.Column, out var cell))
                {
                    if (edit.After is null && edit.Style is null && edit.AfterArray is null) continue;
                    cell = new XElement(ns + "c", new XAttribute("r", SpreadsheetCoordinates.Address(rowIndex, edit.Column)));
                    if (nextColumn < originals.Length) originals[nextColumn].Value.AddBeforeSelf(cell);
                    else if (trailing is not null)
                        trailing.AddBeforeSelf(cell);
                    else row.Add(cell);
                }
                if (edit.ContentChanged)
                {
                    if ((string?)cell.Attribute("t") == "s") sharedStringsChanged = true;
                    if (edit.Before?.Formula != edit.After?.Formula || edit.BeforeArray != edit.AfterArray) formulaLayoutChanged = true;
                    SetXlsxCell(cell, edit, ns);
                }
                if (edit.Style is not null)
                {
                    string inherited = (string?)row.Attribute("s") ?? (string?)columns.FirstOrDefault(column =>
                        (int?)column.Attribute("min") <= edit.Column && (int?)column.Attribute("max") >= edit.Column)?.Attribute("style") ?? "0";
                    styles!.Apply(cell, edit.Style, inherited);
                }
            }
        }
        if (worksheet.Element(ns + "dimension") is { } dimension)
        {
            var old = ReadRange((string?)dimension.Attribute("ref") ?? "A1");
            var added = edits.Where(edit => edit.After is not null || edit.Style is not null || edit.AfterArray is not null).ToArray();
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
        if (formula is not null && (string?)formula.Attribute("t") is not ("shared" or "array") &&
            edit.Before?.Formula == value?.Formula && value?.Formula is not null)
            formula = new XElement(formula);
        else if (value?.Formula is string expression)
            formula = new XElement(ns + "f", NormalizeFormula(expression, false));
        else formula = null;
        if (edit.AfterArray is { } array)
        {
            if (edit.Row == array.Range.FirstRow && edit.Column == array.Range.FirstColumn)
                formula = new XElement(ns + "f", new XAttribute("t", "array"), new XAttribute("ref", array.Range.Address),
                    NormalizeFormula(array.Formula, false));
            else formula = null;
        }

        cell.Elements().Where(element => element.Name == ns + "f" || element.Name == ns + "v" || element.Name == ns + "is").Remove();
        cell.Attribute("t")?.Remove();
        if (formula is not null) cell.AddFirst(formula);
        if (value is null) return; // Keep formatting and metadata on a deleted cell.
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
