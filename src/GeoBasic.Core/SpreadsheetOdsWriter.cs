using System.Xml.Linq;

namespace GeoBasic.Core;

internal static partial class SpreadsheetWorkbookWriter
{
    private sealed record Segment(long Start, long Count, XElement Element);

    private static void UpdateOds(SpreadsheetWorkbookReader reader, Dictionary<string, SheetEdit> changes,
        Dictionary<string, XDocument> replacements, bool hasCommonStyles)
    {
        var document = reader.ReadPart("content.xml");
        var root = document.Root ?? throw new InvalidOperationException("The OpenDocument content is empty.");
        var spreadsheet = root.Element(Office + "body")?.Element(Office + "spreadsheet")
            ?? throw new InvalidOperationException("The OpenDocument package does not contain a spreadsheet.");
        OdfStyles? styles = changes.Values.Any(edit => edit.Changes.Any(change => change.Style is not null))
            ? new OdfStyles(root, hasCommonStyles ? reader.ReadPart("styles.xml") : null) : null;
        if (root.GetNamespaceOfPrefix("of") is null)
            root.SetAttributeValue(XNamespace.Xmlns + "of", "urn:oasis:names:tc:opendocument:xmlns:of:1.2");
        foreach (var sheet in spreadsheet.Elements(Table + "table").ToArray())
        {
            string name = (string?)sheet.Attribute(Table + "name") ?? "";
            if (!changes.Remove(name, out var edit)) continue;
            if ((string?)sheet.Attribute(Table + "protected") is "true" or "1")
                throw new InvalidOperationException("A protected OpenDocument worksheet cannot be edited.");
            UpdateOdfSheet(sheet, edit.Changes, styles);
        }
        foreach (var (name, edit) in changes)
        {
            if (edit.Before is not null)
                throw new InvalidOperationException("A changed sheet was not found in the OpenDocument workbook.");
            var sheet = EmptyOdfSheet(name);
            if (spreadsheet.Elements(Table + "table").LastOrDefault() is { } last)
                last.AddAfterSelf(sheet);
            else spreadsheet.Add(sheet);
            UpdateOdfSheet(sheet, edit.Changes, styles);
        }
        replacements.Add("content.xml", document);
    }

    private static void UpdateOdfSheet(XElement sheet, Change[] edits, OdfStyles? styles)
    {
        var columns = Segments(OdfColumns(sheet), "number-columns-repeated");
        string ColumnStyle(int column) => (string?)columns.FirstOrDefault(segment =>
            segment.Start <= column && column < segment.Start + segment.Count)?.Element.Attribute(Table + "default-cell-style-name") ?? "";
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
                UpdateOdfRow(segment.Element, groups[first].ToArray(), styles, ColumnStyle);
                continue;
            }
            if (segment.Element.DescendantsAndSelf().Any(IsOdfMerged))
                throw new InvalidOperationException("Editing a repeated OpenDocument row containing merged cells is unsupported.");
            long next = segment.Start;
            for (int i = first; i < groupIndex; i++)
            {
                var group = groups[i];
                if (next < group.Key) segment.Element.AddBeforeSelf(CloneRun(segment.Element, "number-rows-repeated", group.Key - next, checked((int)(next - segment.Start))));
                var row = CloneRun(segment.Element, "number-rows-repeated", 1, checked((int)(group.Key - segment.Start)));
                UpdateOdfRow(row, group.ToArray(), styles, ColumnStyle);
                segment.Element.AddBeforeSelf(row);
                next = group.Key + 1L;
            }
            if (next < end) segment.Element.AddBeforeSelf(CloneRun(segment.Element, "number-rows-repeated", end - next, checked((int)(next - segment.Start))));
            segment.Element.Remove();
        }
        XElement? appendedRow = null;
        void AppendRow(XElement row)
        {
            if (appendedRow is null) AppendOdfRow(sheet, row);
            else appendedRow.AddAfterSelf(row);
            appendedRow = row;
        }
        while (groupIndex < groups.Length)
        {
            var group = groups[groupIndex++];
            if (group.Key > end)
                AppendRow(CloneRun(new XElement(Table + "table-row"), "number-rows-repeated", group.Key - end));
            var row = new XElement(Table + "table-row");
            UpdateOdfRow(row, group.ToArray(), styles, ColumnStyle);
            AppendRow(row);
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

    private static XElement CloneRun(XElement template, string attribute, long count, int rowDelta = 0, int columnDelta = 0)
    {
        var clone = new XElement(template);
        clone.SetAttributeValue(Table + attribute, count == 1 ? null : count);
        if (rowDelta != 0 || columnDelta != 0)
            foreach (var element in clone.DescendantsAndSelf())
                if (element.Attribute(Table + "formula") is { } formula)
                    formula.Value = SpreadsheetFormulaCopy.Translate(formula.Value, rowDelta, columnDelta);
        return clone;
    }

    private static IEnumerable<XElement> OdfColumns(XElement container)
    {
        foreach (var element in container.Elements())
        {
            if (element.Name == Table + "table-column") yield return element;
            else if (element.Name == Table + "table-columns" || element.Name == Table + "table-column-group" ||
                element.Name == Table + "table-header-columns")
                foreach (var column in OdfColumns(element)) yield return column;
        }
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

    private static void UpdateOdfRow(XElement row, Change[] edits, OdfStyles? styles, Func<int, string> columnStyle)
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
            if (IsOdfMerged(segment.Element) && (segment.Element.Attribute(Table + "number-columns-spanned") is not null ||
                segment.Element.Attribute(Table + "number-rows-spanned") is not null ||
                edits.Skip(first).Take(editIndex - first).Any(edit => edit.BeforeArray is null)))
                throw new InvalidOperationException("A merged OpenDocument cell cannot be edited.");
            if (segment.Count == 1)
            {
                ApplyOdfCell(segment.Element, edits[first], styles, row, columnStyle);
                continue;
            }
            long next = segment.Start;
            for (int i = first; i < editIndex; i++)
            {
                var edit = edits[i];
                if (next < edit.Column)
                    segment.Element.AddBeforeSelf(CloneRun(segment.Element, "number-columns-repeated", edit.Column - next, columnDelta: checked((int)(next - segment.Start))));
                var cell = CloneRun(segment.Element, "number-columns-repeated", 1, columnDelta: checked((int)(edit.Column - segment.Start)));
                ApplyOdfCell(cell, edit, styles, row, columnStyle);
                segment.Element.AddBeforeSelf(cell);
                next = edit.Column + 1L;
            }
            if (next < end) segment.Element.AddBeforeSelf(CloneRun(segment.Element, "number-columns-repeated", end - next, columnDelta: checked((int)(next - segment.Start))));
            segment.Element.Remove();
        }
        XElement? appendedCell = null;
        void AppendCell(XElement cell)
        {
            if (appendedCell is null) AppendOdfCell(row, cell);
            else appendedCell.AddAfterSelf(cell);
            appendedCell = cell;
        }
        while (editIndex < edits.Length)
        {
            var edit = edits[editIndex++];
            if (edit.Column > end)
                AppendCell(CloneRun(new XElement(Table + "table-cell"), "number-columns-repeated", edit.Column - end));
            var cell = new XElement(Table + "table-cell");
            ApplyOdfCell(cell, edit, styles, row, columnStyle);
            AppendCell(cell);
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

    private static void ApplyOdfCell(XElement cell, Change edit, OdfStyles? styles, XElement row, Func<int, string> columnStyle)
    {
        if (edit.ContentChanged) SetOdfCell(cell, edit);
        if (edit.Style is not null)
            styles!.Apply(cell, edit.Style, (string?)row.Attribute(Table + "default-cell-style-name") ?? columnStyle(edit.Column));
    }

    private static void SetOdfCell(XElement cell, Change edit)
    {
        if (cell.Elements(Table + "table").Any())
            throw new InvalidOperationException("A nested OpenDocument table cell cannot be edited.");
        if (edit.BeforeArray is not null || edit.AfterArray is not null)
        {
            cell.Name = Table + "table-cell";
            cell.Attribute(Table + "number-matrix-rows-spanned")?.Remove();
            cell.Attribute(Table + "number-matrix-columns-spanned")?.Remove();
            if (edit.AfterArray is { } array)
            {
                if (edit.Row == array.Range.FirstRow && edit.Column == array.Range.FirstColumn)
                {
                    cell.SetAttributeValue(Table + "number-matrix-rows-spanned", array.Range.LastRow - array.Range.FirstRow + 1);
                    cell.SetAttributeValue(Table + "number-matrix-columns-spanned", array.Range.LastColumn - array.Range.FirstColumn + 1);
                }
                else cell.Name = Table + "covered-table-cell";
            }
        }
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
        if (edit.AfterArray is { } group && edit.Row == group.Range.FirstRow && edit.Column == group.Range.FirstColumn)
            cell.SetAttributeValue(Table + "formula", NormalizeFormula(group.Formula, true));
        else if (edit.AfterArray is null && value?.Formula is string expression)
            cell.SetAttributeValue(Table + "formula", edit.Before?.Formula == expression && originalFormula is not null
                ? originalFormula : NormalizeFormula(expression, true));
        if (value is null) return;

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
