using System.IO.Compression;
using System.Xml.Linq;
using GeoBasic.Core;

internal static class SpreadsheetWorkbookWriterTests
{
    internal static void Run()
    {
        Check(SpreadsheetWorkbookWriter.NormalizeFormula("=SUM('Other sheet'!a1:b2,2)", true) ==
            "of:=SUM([$'Other sheet'.A1:.B2];2)", "OpenFormula worksheet range translation.");
        Check(SpreadsheetWorkbookWriter.NormalizeFormula("of:=SUM([$'Other sheet'.A1:.B2];2)", false) ==
            "SUM('Other sheet'!A1:B2,2)", "Excel worksheet range translation.");
        string directory = Directory.CreateTempSubdirectory("geobasic-workbook-writer-").FullName;
        try
        {
            foreach (string extension in new[] { ".xlsx", ".ods" })
            {
                string original = Path.Combine(directory, "original" + extension);
                string candidate = Path.Combine(directory, "candidate" + extension);
                if (extension == ".xlsx") CreateXlsx(original);
                else CreateOds(original);
                var before = SpreadsheetWorkbookReader.Read(original);
                var source = before[0];
                var cells = source.Cells.ToDictionary(cell => (cell.Row, cell.Column));
                cells[(2, 1)] = Cell(2, 1, "  A changed _x000D_ value\r\n", "String");
                cells[(2, 2)] = Cell(2, 2, 11L, "Integer", "=5+6");
                cells[(3, 1)] = Cell(3, 1, true, "Boolean");
                cells[(3, 2)] = Cell(3, 2, null, "Null");
                cells.Remove((4, 1));
                cells[(8, 3)] = Cell(8, 3, 3.0, "Double");
                cells[(8, 4)] = Cell(8, 4, "#DIV/0!", "Error", "=1/0");
                cells[(8, 5)] = Cell(8, 5, 10L, "Integer", "=SUM('Other sheet'!A1:B2)");

                SpreadsheetWorkbookWriter.Write(original, candidate, before,
                    [source with { Cells = cells.Values.ToArray() }, before[1]]);
                var reopened = SpreadsheetWorkbookReader.Read(candidate);
                var after = reopened[0].Cells.ToDictionary(cell => (cell.Row, cell.Column));
                Check(after.Count == cells.Count, "Changed cell count.");
                foreach (var (coordinate, expected) in cells)
                {
                    Check(after.TryGetValue(coordinate, out var actual), $"Cell {coordinate} was lost.");
                    Check(actual!.Value.Kind == expected.Value.Kind &&
                        Equals(actual.Value.Value.Value, expected.Value.Value.Value), $"Wrong typed value at {coordinate}.");
                    Check((actual.Value.Formula is null) == (expected.Value.Formula is null), $"Wrong formula at {coordinate}.");
                }
                Check(!after.ContainsKey((4, 1)), "Deletion must leave a blank coordinate.");
                var computed = SpreadsheetFormulaEvaluator.Recalculate(reopened)[0].Cells.Single(cell => cell.Row == 8 && cell.Column == 5);
                Check(Equals(computed.Value.Value.Value, 10L), "Cross-sheet formula range must recalculate after reopening.");
                Check(ReadPart(original, "custom/preserved.xml") == ReadPart(candidate, "custom/preserved.xml"),
                    "Unrelated package entry was modified.");
                if (extension == ".xlsx")
                {
                    var xml = XDocument.Parse(ReadPart(candidate, "xl/worksheets/sheet1.xml"));
                    XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    var changed = xml.Descendants(ns + "c").Single(cell => (string?)cell.Attribute("r") == "A2");
                    Check((string?)changed.Attribute("s") == "2", "The style of a changed XLSX cell was discarded.");
                }
                else
                {
                    var xml = XDocument.Parse(ReadPart(candidate, "content.xml"));
                    XNamespace ns = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
                    Check(xml.Descendants(ns + "table-cell").Any(cell =>
                        (string?)cell.Attribute(ns + "style-name") == "emphasis"), "ODS cell style was discarded.");
                    using var zip = ZipFile.OpenRead(candidate);
                    Check(zip.Entries[0].FullName == "mimetype" &&
                        zip.Entries[0].Length == zip.Entries[0].CompressedLength, "ODS mimetype must be first and stored.");
                }
                Check(SpreadsheetWorkbookReader.Read(original)[0].Cells.Count == source.Cells.Count,
                    "Original workbook was unexpectedly modified.");
                CreateAndFormat(directory, extension);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void CreateAndFormat(string directory, string extension)
    {
        string path = Path.Combine(directory, "created" + extension);
        string candidate = Path.Combine(directory, "styled" + extension);
        string next = Path.Combine(directory, "updated" + extension);
        SpreadsheetWorkbookWriter.Create(path, "First");
        var empty = SpreadsheetWorkbookReader.Read(path);
        Check(empty.Count == 1 && empty[0].Name == "First" && empty[0].Cells.Count == 0, "New empty workbook.");
        var array = new SpreadsheetArrayFormula(SpreadsheetRange.Parse("B1:B2"), "=A1:A2*2");
        var sheet = new SpreadsheetSheet("Second", [
            Cell(1, 1, 3L, "Integer"), Cell(2, 1, 4L, "Integer"),
            Cell(1, 2, 6L, "Integer", array.Formula), Cell(2, 2, 8L, "Integer"),
            Cell(1, 3, 4L, "Integer", "=A1+1"), Cell(2, 3, 5L, "Integer", "=A2+1")
        ]) { ArrayFormulas = [array] };
        var formatting = SpreadsheetFormat.Create("Second", SpreadsheetRange.Parse("A1:D2"),
            new Dictionary<string, string> { ["Bold"] = "True", ["FontColor"] = "#123456", ["NumberFormat"] = "Integer" });
        SpreadsheetWorkbookWriter.Write(path, candidate, empty, [empty[0], sheet], [formatting]);
        var read = SpreadsheetWorkbookReader.Read(candidate);
        Check(read.Count == 2 && read[1].Name == "Second" && read[1].Cells.Count == 6, "Styles must leave unused coordinates blank.");
        Check(read[1].ArrayFormulas.Single().Range.Address == "B1:B2", "Native array group round trip.");
        Check(Equals(read[1].Cells.Single(cell => cell.Row == 2 && cell.Column == 2).Value.Value.Value, 8L), "Native array follower cache.");
        string stylePart = extension == ".xlsx" ? "xl/styles.xml" : "content.xml";
        var styled = ReadPart(candidate, stylePart);
        Check(styled.Contains("123456", StringComparison.Ordinal), "Native font colour.");
        if (extension == ".xlsx")
        {
            // Simulate a workbook written by Excel with shared native formulas.
            const string worksheet = "xl/worksheets/sheet2.xml";
            using var zip = ZipFile.Open(candidate, ZipArchiveMode.Update);
            var entry = zip.GetEntry(worksheet)!;
            XDocument xml;
            using (var stream = entry.Open()) xml = XDocument.Load(stream);
            XNamespace ns = xml.Root!.Name.Namespace;
            var anchor = xml.Descendants(ns + "c").Single(cell => (string?)cell.Attribute("r") == "C1").Element(ns + "f")!;
            anchor.SetAttributeValue("t", "shared");
            anchor.SetAttributeValue("si", "0");
            anchor.SetAttributeValue("ref", "C1:C2");
            var follower = xml.Descendants(ns + "c").Single(cell => (string?)cell.Attribute("r") == "C2").Element(ns + "f")!;
            follower.SetAttributeValue("t", "shared");
            follower.SetAttributeValue("si", "0");
            follower.Value = "";
            entry.Delete();
            using var newEntry = zip.CreateEntry(worksheet).Open();
            xml.Save(newEntry);
        }
        read = SpreadsheetWorkbookReader.Read(candidate);
        var cells = read[1].Cells.Select(cell => cell.Row == 1 && cell.Column == 1 ? Cell(1, 1, 10L, "Integer") : cell).ToArray();
        var updated = SpreadsheetFormulaEvaluator.Recalculate([read[0], read[1] with { Cells = cells }]);
        var style2 = SpreadsheetFormat.Create("Second", SpreadsheetRange.Parse("A1"),
            new Dictionary<string, string> { ["Italic"] = "True" });
        SpreadsheetWorkbookWriter.Write(candidate, next, read, updated, [style2]);
        var result = SpreadsheetWorkbookReader.Read(next)[1];
        Check(result.ArrayFormulas.Single().Range.Address == "B1:B2", "Array group survives subsequent write.");
        Check(Equals(result.Cells.Single(cell => cell.Row == 1 && cell.Column == 2).Value.Value.Value, 20L),
            "Array anchor cache recalculated.");
        Check(Equals(result.Cells.Single(cell => cell.Row == 2 && cell.Column == 3).Value.Value.Value, 5L),
            "Shared formula follower remains independent.");
        if (extension == ".xlsx")
        {
            var xml = XDocument.Parse(ReadPart(next, "xl/worksheets/sheet2.xml"));
            XNamespace ns = xml.Root!.Name.Namespace;
            Check(!xml.Descendants(ns + "f").Any(formula => (string?)formula.Attribute("t") == "shared"),
                "Shared native formula markers expanded safely.");
            Check(xml.Descendants(ns + "f").Any(formula => (string?)formula.Attribute("t") == "array" &&
                (string?)formula.Attribute("ref") == "B1:B2"), "Array native formula marker preserved.");
        }
    }

    private static SpreadsheetCell Cell(int row, int column, object? value, string kind, string? formula = null) =>
        new(row, column, new(new DatabaseValue(value), kind, formula));

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string ReadPart(string path, string part)
    {
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry(part)!.Open());
        return reader.ReadToEnd();
    }

    private static void Part(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(text);
    }

    private static void CreateXlsx(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Part(zip, "_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
            """);
        Part(zip, "xl/workbook.xml", """
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/><sheet name="Other sheet" sheetId="2" r:id="rId2"/></sheets></workbook>
            """);
        Part(zip, "xl/_rels/workbook.xml.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/></Relationships>
            """);
        Part(zip, "xl/worksheets/sheet1.xml", """
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><dimension ref="A1:B4"/>
            <sheetData>
              <row r="1"><c r="A1" t="inlineStr"><is><t>Title</t></is></c></row>
              <row r="2"><c r="A2" s="2" t="inlineStr"><is><t>Old text</t></is></c><c r="B2"><f>5+4</f><v>9</v></c></row>
              <row r="4"><c r="A4"><v>99</v></c></row>
            </sheetData></worksheet>
            """);
        Part(zip, "xl/worksheets/sheet2.xml", """
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
              <row r="1"><c r="A1"><v>1</v></c><c r="B1"><v>2</v></c></row>
              <row r="2"><c r="A2"><v>3</v></c><c r="B2"><v>4</v></c></row>
            </sheetData></worksheet>
            """);
        Part(zip, "[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
            <Default Extension="xml" ContentType="application/xml"/><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
            <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        Part(zip, "custom/preserved.xml", "<metadata>Keep me</metadata>");
    }

    private static void CreateOds(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Part(zip, "mimetype", "application/vnd.oasis.opendocument.spreadsheet");
        Part(zip, "content.xml", """
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"><office:body><office:spreadsheet>
            <table:table table:name="Sheet1">
              <table:table-row><table:table-cell office:value-type="string"><text:p>Title</text:p></table:table-cell></table:table-row>
              <table:table-row><table:table-cell table:style-name="emphasis" office:value-type="string"><text:p>Old text</text:p></table:table-cell>
              <table:table-cell table:formula="of:=5+4" office:value-type="float" office:value="9"/></table:table-row>
              <table:table-row><table:table-cell table:number-columns-repeated="1000"/></table:table-row>
              <table:table-row table:number-rows-repeated="2"><table:table-cell office:value-type="float" office:value="99"/></table:table-row>
              <table:table-row table:number-rows-repeated="1000000"><table:table-cell table:number-columns-repeated="1000"/></table:table-row>
            </table:table>
            <table:table table:name="Other sheet">
              <table:table-row><table:table-cell office:value-type="float" office:value="1"/><table:table-cell office:value-type="float" office:value="2"/></table:table-row>
              <table:table-row><table:table-cell office:value-type="float" office:value="3"/><table:table-cell office:value-type="float" office:value="4"/></table:table-row>
            </table:table>
            </office:spreadsheet></office:body></office:document-content>
            """);
        Part(zip, "custom/preserved.xml", "<metadata>Keep me</metadata>");
    }
}
