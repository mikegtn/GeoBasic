using System.Xml.Linq;

namespace GeoBasic.Core;

internal static partial class SpreadsheetWorkbookWriter
{
    private sealed record Segment(long Start, long Count, XElement Element);

    private static void UpdateOds(SpreadsheetWorkbookReader reader, Dictionary<string, Change[]> changes,
        Dictionary<string, XDocument> replacements)
    {
        var document = reader.ReadPart("content.xml");
        var spreadsheet = document.Root?.Element(Office + "body")?.Element(Office + "spreadsheet")
            ?? throw new InvalidOperationException("The OpenDocument package does not contain a spreadsheet.");
        foreach (var sheet in spreadsheet.Elements(Table + "table"))
        {
            string name = (string?)sheet.Attribute(Table + "name") ?? "";
            if (!changes.Remove(name, out var edits)) continue;
            if ((string?)sheet.Attribute(Table + "protected") is "true" or "1")
                throw new InvalidOperationException("A protected OpenDocument worksheet cannot be edited.");
            if (sheet.Descendants(Table + "table-cell").Any(cell =>
                cell.Attribute(Table + "number-matrix-columns-spanned") is not null ||
                cell.Attribute(Table + "number-matrix-rows-spanned") is not null))
                throw new InvalidOperationException("Editing OpenDocument worksheets containing matrix formulas is unsupported.");
            UpdateOdfSheet(sheet, edits);
        }
        if (changes.Count > 0) throw new InvalidOperationException("A changed sheet was not found in the OpenDocument workbook.");
        replacements.Add("content.xml", document);
    }

    private static void UpdateOdfSheet(XElement sheet, Change[] edits)
    {
        var groups = edits.GroupBy(edit => edit.Row).ToArray();
        var segments = Segments(SpreadsheetWorkbookReader.OdfRows(sheet), "number-rows-repeated");
        int groupIndex = 0;
        long end = 1;
        foreach (var segment in segments)
        {
            end = checked(segment.Start + segment.Count);
            int first = groupIndex;
            while (groupIndex < groups.Length && groups[groupIndex].Key < end) groupIndex++;
            if (first == groupIndex) continue;
            if (segment.Count == 1)
            {
                UpdateOdfRow(segment.Element, groups[first].ToArray());
                continue;
            }
            if (segment.Element.DescendantsAndSelf().Any(element => element.Attribute(Table + "formula") is not null ||
                IsOdfMerged(element)))
                throw new InvalidOperationException("Editing a repeated OpenDocument row containing formulas or merged cells is unsupported.");
            long next = segment.Start;
            for (int i = first; i < groupIndex; i++)
            {
                var group = groups[i];
                if (next < group.Key) segment.Element.AddBeforeSelf(CloneRun(segment.Element, "number-rows-repeated", group.Key - next));
                var row = CloneRun(segment.Element, "number-rows-repeated", 1);
                UpdateOdfRow(row, group.ToArray());
                segment.Element.AddBeforeSelf(row);
                next = group.Key + 1L;
            }
            if (next < end) segment.Element.AddBeforeSelf(CloneRun(segment.Element, "number-rows-repeated", end - next));
            segment.Element.Remove();
        }
        while (groupIndex < groups.Length)
        {
            var group = groups[groupIndex++];
            if (group.Key > end)
                AppendOdfRow(sheet, CloneRun(new XElement(Table + "table-row"), "number-rows-repeated", group.Key - end));
            var row = new XElement(Table + "table-row");
            UpdateOdfRow(row, group.ToArray());
            AppendOdfRow(sheet, row);
            end = group.Key + 1L;
        }
    }

    private static Segment[] Segments(IEnumerable<XElement> elements, string attribute)
    {
        var result = new List<Segment>();
        long start = 1;
        foreach (var element in elements)
        {
            long count = SpreadsheetWorkbookReader.Repetition(element, attribute);
            result.Add(new(start, count, element));
            start = checked(start + count);
        }
        return result.ToArray();
    }

    private static XElement CloneRun(XElement template, string attribute, long count)
    {
        var clone = new XElement(template);
        clone.SetAttributeValue(Table + attribute, count == 1 ? null : count);
        return clone;
    }

    private static void AppendOdfRow(XElement sheet, XElement row)
    {
        if (sheet.Elements().LastOrDefault(IsRowContainer) is { } lastRow)
            lastRow.AddAfterSelf(row);
        else if (sheet.Elements().LastOrDefault(element => element.Name == Table + "table-column" ||
            element.Name == Table + "table-columns" || element.Name == Table + "table-column-group" ||
            element.Name == Table + "table-header-columns") is { } lastColumn)
            lastColumn.AddAfterSelf(row);
        else if (sheet.Elements().FirstOrDefault(element => element.Name == Table + "shapes" ||
            element.Name == Table + "named-expressions" || element.Name.LocalName == "conditional-formats") is { } after)
            after.AddBeforeSelf(row);
        else sheet.Add(row);
    }

    private static bool IsRowContainer(XElement element) => element.Name == Table + "table-row" ||
        element.Name == Table + "table-row-group" || element.Name == Table + "table-header-rows" ||
        element.Name == Table + "table-rows";

    private static void UpdateOdfRow(XElement row, Change[] edits)
    {
        var segments = Segments(row.Elements().Where(element => element.Name == Table + "table-cell" ||
            element.Name == Table + "covered-table-cell"), "number-columns-repeated");
        int editIndex = 0;
        long end = 1;
        foreach (var segment in segments)
        {
            end = checked(segment.Start + segment.Count);
            int first = editIndex;
            while (editIndex < edits.Length && edits[editIndex].Column < end) editIndex++;
            if (first == editIndex) continue;
            if (IsOdfMerged(segment.Element))
                throw new InvalidOperationException("A merged or matrix OpenDocument cell cannot be edited.");
            if (segment.Count == 1)
            {
                SetOdfCell(segment.Element, edits[first]);
                continue;
            }
            if (segment.Element.Attribute(Table + "formula") is not null)
                throw new InvalidOperationException("Editing a repeated OpenDocument formula cell is unsupported.");
            long next = segment.Start;
            for (int i = first; i < editIndex; i++)
            {
                var edit = edits[i];
                if (next < edit.Column)
                    segment.Element.AddBeforeSelf(CloneRun(segment.Element, "number-columns-repeated", edit.Column - next));
                var cell = CloneRun(segment.Element, "number-columns-repeated", 1);
                SetOdfCell(cell, edit);
                segment.Element.AddBeforeSelf(cell);
                next = edit.Column + 1L;
            }
            if (next < end) segment.Element.AddBeforeSelf(CloneRun(segment.Element, "number-columns-repeated", end - next));
            segment.Element.Remove();
        }
        while (editIndex < edits.Length)
        {
            var edit = edits[editIndex++];
            if (edit.Column > end)
                AppendOdfCell(row, CloneRun(new XElement(Table + "table-cell"), "number-columns-repeated", edit.Column - end));
            var cell = new XElement(Table + "table-cell");
            SetOdfCell(cell, edit);
            AppendOdfCell(row, cell);
            end = edit.Column + 1L;
        }
    }

    private static bool IsOdfMerged(XElement element) => element.Name == Table + "covered-table-cell" ||
        element.Attribute(Table + "number-columns-spanned") is not null ||
        element.Attribute(Table + "number-rows-spanned") is not null ||
        element.Attribute(Table + "number-matrix-columns-spanned") is not null ||
        element.Attribute(Table + "number-matrix-rows-spanned") is not null;

    private static void AppendOdfCell(XElement row, XElement cell)
    {
        if (row.Elements().LastOrDefault(element => element.Name == Table + "table-cell" ||
            element.Name == Table + "covered-table-cell") is { } lastCell)
            lastCell.AddAfterSelf(cell);
        else row.Add(cell);
    }

    private static void SetOdfCell(XElement cell, Change edit)
    {
        if (cell.Elements(Table + "table").Any())
            throw new InvalidOperationException("A nested OpenDocument table cell cannot be edited.");
        string? oldType = (string?)cell.Attribute(Office + "value-type");
        string? currency = (string?)cell.Attribute(Office + "currency");
        string? originalFormula = (string?)cell.Attribute(Table + "formula");
        var value = edit.After;
        cell.Attributes().Where(attribute => attribute.Name.Namespace == Office &&
            attribute.Name.LocalName is "value-type" or "value" or "boolean-value" or "string-value" or "date-value" or "time-value" or "currency").Remove();
        cell.Attribute(CalcExt + "value-type")?.Remove();
        cell.Attribute(ExplicitNull + "null")?.Remove();
        cell.Attribute(Table + "formula")?.Remove();
        // Keep annotations, validation, style attributes and unrelated structures.
        cell.Elements(Text + "p").Remove();
        if (value is null) return;
        if (value.Formula is string expression)
            cell.SetAttributeValue(Table + "formula", edit.Before?.Formula == expression && originalFormula is not null
                ? originalFormula : NormalizeFormula(expression, true));

        string display = FormatScalar(value);
        switch (value.Kind)
        {
            case "Null":
                cell.SetAttributeValue(Office + "value-type", "void");
                if (value.Formula is null) cell.SetAttributeValue(ExplicitNull + "null", "true");
                return;
            case "Integer":
            case "Double":
                cell.SetAttributeValue(Office + "value-type", oldType is "currency" or "percentage" ? oldType : "float");
                if (oldType == "currency" && currency is not null) cell.SetAttributeValue(Office + "currency", currency);
                cell.SetAttributeValue(Office + "value", display);
                break;
            case "Boolean":
                cell.SetAttributeValue(Office + "value-type", "boolean");
                cell.SetAttributeValue(Office + "boolean-value", display);
                display = display.ToUpperInvariant();
                break;
            case "DateTime":
                cell.SetAttributeValue(Office + "value-type", "date");
                cell.SetAttributeValue(Office + "date-value", display);
                break;
            case "Duration":
                cell.SetAttributeValue(Office + "value-type", "time");
                cell.SetAttributeValue(Office + "time-value", display);
                break;
            case "String":
            case "Error":
                cell.SetAttributeValue(Office + "value-type", "string");
                cell.SetAttributeValue(Office + "string-value", display);
                if (value.Kind == "Error") cell.SetAttributeValue(CalcExt + "value-type", "error");
                break;
            default: throw new InvalidOperationException($"OpenDocument cannot store a cell of kind '{value.Kind}'.");
        }
        cell.AddFirst(OdfParagraph(display));
    }

    private static XElement OdfParagraph(string text)
    {
        var paragraph = new XElement(Text + "p");
        int start = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char marker = text[index];
            if (marker is not (' ' or '\t' or '\n')) continue;
            if (index > start) paragraph.Add(new XText(text[start..index]));
            if (marker == ' ')
            {
                start = index;
                while (index + 1 < text.Length && text[index + 1] == ' ') index++;
                int count = index - start + 1;
                paragraph.Add(new XElement(Text + "s", count == 1 ? null : new XAttribute(Text + "c", count)));
            }
            else paragraph.Add(new XElement(Text + (marker == '\t' ? "tab" : "line-break")));
            start = index + 1;
        }
        if (start < text.Length) paragraph.Add(new XText(text[start..]));
        return paragraph;
    }
}
