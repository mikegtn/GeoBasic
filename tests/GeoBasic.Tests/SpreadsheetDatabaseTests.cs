using System.IO.Compression;
using System.Security.Cryptography;
using GeoBasic.Core;

internal static class SpreadsheetDatabaseTests
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-spreadsheet-");
        try
        {
            string xlsx = Path.Combine(directory.FullName, "fixture.xlsx");
            string ods = Path.Combine(directory.FullName, "fixture.ods");
            WriteXlsx(xlsx);
            WriteOds(ods);
            string program = Path.Combine(directory.FullName, "spreadsheet.bas");
            string compiled = Path.ChangeExtension(program, ".blc");
            File.WriteAllText(program, Program);
            BasicEngine.CompileFile(program, compiled);

            foreach (string path in new[] { xlsx, ods })
            {
                byte[] before = SHA256.HashData(File.ReadAllBytes(path));
                string source = $"Data Source={path};Header Row=2";
                InspectWorkbook(source, path == ods);
                foreach (string entry in new[] { program, compiled })
                {
                    using var input = new StringReader(source);
                    using var output = new StringWriter();
                    BasicEngine.RunFile(entry, output, input);
                    if (output.ToString().ReplaceLineEndings("\n") != "Spreadsheet\nTrue\nBristol\n13\nBRI\n26\nTrue\n1\n")
                        throw new InvalidOperationException($"Unexpected workbook query result: {output}");
                }
                Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "Workbook file was modified.");

                using var alternative = DatabaseDrivers.Open(Path.GetExtension(path)[1..],
                    $"Data Source={path};Header Row=2;Title Column=B");
                Check(alternative.Select(new DatabaseQuery("Stations_Stops").Where("_Row", "=", new DatabaseValue(3L))
                    .Project(["_RowTitle"]))[0].Values[0].Value as string == "Bristol", "Alternate row title column.");
            }
            using var plainPath = DatabaseDrivers.Open("Spreadsheet", xlsx);
            Check(plainPath.Columns("Stations_Stops").Contains("Region_stations"), "Plain paths use the first physical header row.");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void InspectWorkbook(string source, bool repeated)
    {
        using var connection = DatabaseDrivers.Open("Spreadsheet", source);
        Check(connection.SupportsTransactions && connection.SupportsSavepoints,
            "A writable spreadsheet supports transactions and savepoints.");
        Check(connection.SupportsJoinedQueries && connection.SupportsAdvancedQueries && connection.SupportsAnalyticQueries,
            "Snapshot supports ordinary portable query expressions.");
        Check(connection.TransactionState == DatabaseTransactionState.Inactive, "No active workbook transaction.");
        Check(connection.Tables().Contains("Stations_Stops") && connection.Tables().Contains("Stations_Stops_Cells") &&
            connection.Tables().Contains("_Sheets"), "Workbook table discovery.");
        Check(connection.Columns("Stations_Stops").SequenceEqual(
            new[] { "_Row", "_RowTitle", "Code", "Station_Name", "Platforms", "Active", "E", "Station_Name_2" }),
            "Header sanitisation, unnamed and duplicate columns.");
        var rowQuery = new DatabaseQuery("Stations_Stops").OrderBy("_Row");
        var rows = connection.Select(rowQuery);
        Check(rows.Count == (repeated ? 4 : 3), "Header and blank rows excluded, repeated rows retained.");
        Check((long)rows[0].Values[0].Value! == 3 && Equals(rows[0].Values[1].Value, "BRI") &&
            Equals(rows[0].Values[3].Value, "Bristol") && Equals(rows[0].Values[4].Value, 13L), "Typed row values.");
        Check(rows[1].Values[4].Value is null, "An absent cell is SQL NULL in its row.");
        Check((long)rows[2].Values[0].Value! == 6 && Equals(rows[2].Values[4].Value, 2.5), "Sparse coordinates and fractional numbers.");
        if (repeated)
        {
            Check((long)rows[3].Values[0].Value! == 7L && Equals(rows[3].Values[2].Value, "BDM"), "Repeated ODS row.");
            var duplicated = connection.Select(new DatabaseQuery("Repeated").Project(["Title", "Title_2"]))[0];
            Check(Equals(duplicated.Values[0].Value, 7L) && Equals(duplicated.Values[1].Value, 7L), "Repeated populated ODS column.");
        }

        var cells = new DatabaseQuery("Stations_Stops_Cells");
        var active = connection.Select(cells.Where("Address", "=", new DatabaseValue("D3"))
            .Project(["Row", "Column", "Value", "Kind", "RowTitle", "ColumnTitle"]))[0];
        Check(Equals(active.Values[0].Value, 3L) && Equals(active.Values[1].Value, "D") &&
            Equals(active.Values[2].Value, 1L) && Equals(active.Values[3].Value, "Boolean") &&
            Equals(active.Values[4].Value, "BRI") && Equals(active.Values[5].Value, "Active"), "Boolean cell coordinates and titles.");
        var cached = connection.Select(cells.Where("Address", "=", new DatabaseValue("E3")).Project(["Value", "Formula"]))[0];
        Check(Equals(cached.Values[0].Value, 26L) && cached.Values[1].Value is string formula && formula.Contains("C3"),
            "Formula cached value and formula metadata.");
        var uncached = connection.Select(cells.Where("Address", "=", new DatabaseValue("E4")).Project(["Value", "Kind", "Formula"]))[0];
        Check(Equals(uncached.Values[0].Value, 0L) && Equals(uncached.Values[1].Value, "Integer") && uncached.Values[2].Value is string,
            "Recalculate an uncached formula referring to a blank cell.");
        Check(!connection.Exists(cells.Where("Address", "=", new DatabaseValue("C4"))), "Absent cells do not create cell-view records.");
        var joined = new DatabaseQuery("Stations_Stops").Alias("r").InnerJoin("Stations_Stops_Cells", "c", "r._Row", "c.Row")
            .Where("c.Column", "=", new DatabaseValue("B")).ProjectAs("c.Value", "Station");
        Check(connection.Count(joined) == rows.Count, "Portable joined workbook query.");
        var ranked = new DatabaseQuery("Stations_Stops").Project(["Code"])
            .ProjectAs(DatabaseExpression.Column("*").Window("ROW_NUMBER", new DatabaseWindow().OrderBy("_Row")), "Rank")
            .OrderBy("_Row");
        Check(Equals(connection.Select(ranked)[0].Values[1].Value, 1L), "Portable analytic workbook query.");
        var mapping = connection.Select(new DatabaseQuery("_Sheets").Where("Name", "=", new DatabaseValue("Stations_Stops_Cells"))
            .Project(["TableName", "CellsTableName"]))[0];
        Check(Equals(mapping.Values[0].Value, "Stations_Stops_Cells_2") &&
            Equals(mapping.Values[1].Value, "Stations_Stops_Cells_2_Cells"), "Table-name collisions handled deterministically.");

        connection.BeginTransaction();
        Check(connection.TransactionState == DatabaseTransactionState.Active, "Workbook transaction begins.");
        connection.RollbackTransaction();
        Check(connection.TransactionState == DatabaseTransactionState.Inactive, "Workbook transaction rolls back.");
        Reject(() => connection.Insert("_Sheets", new Dictionary<string, DatabaseValue>()));
        Reject(() => connection.ExecuteSql("DROP TABLE Stations_Stops", new Dictionary<string, DatabaseValue>()));
        Reject(() => connection.QuerySql("SELECT 1", new Dictionary<string, DatabaseValue>()));
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("A spreadsheet write or unmanaged SQL operation was unexpectedly accepted.");
    }

    internal static void WriteXlsx(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Part(zip, "[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>
            </Types>
            """);
        Part(zip, "_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
            """);
        Part(zip, "xl/workbook.xml", """
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>
              <sheet name="Stations &amp; Stops" sheetId="1" r:id="rId1"/><sheet name="Stations_Stops_Cells" sheetId="2" r:id="rId2"/>
            </sheets></workbook>
            """);
        Part(zip, "xl/_rels/workbook.xml.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml" />
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="/xl/worksheets/sheet2.xml" />
              <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings" Target="sharedStrings.xml" />
            </Relationships>
            """);
        Part(zip, "xl/sharedStrings.xml", """
            <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><si><t>Code</t></si><si><r><t>Bri</t></r><r><t>stol</t></r></si></sst>
            """);
        Part(zip, "xl/worksheets/sheet1.xml", """
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
             <row r="1"><c r="A1" t="inlineStr"><is><t>Region stations</t></is></c></row>
             <row r="2"><c r="A2" t="s"><v>0</v></c><c r="B2" t="inlineStr"><is><t>Station Name</t></is></c><c r="C2" t="inlineStr"><is><t>Platforms</t></is></c><c r="D2" t="inlineStr"><is><t>Active</t></is></c><c r="F2" t="inlineStr"><is><t>Station Name</t></is></c></row>
             <row r="3"><c r="A3" t="inlineStr"><is><t>BRI</t></is></c><c r="B3" t="s"><v>1</v></c><c r="C3"><v>13</v></c><c r="D3" t="b"><v>1</v></c><c r="E3"><f>C3*2</f><v>26</v></c><c r="F3" t="inlineStr"><is><t>Local</t></is></c></row>
             <row r="4"><c r="A4" t="inlineStr"><is><t>BTH</t></is></c><c r="B4" t="inlineStr"><is><t>Bath</t></is></c><c r="D4" t="b"><v>0</v></c><c r="E4"><f>C4*2</f></c><c r="F4" t="str"><v/></c></row>
             <row r="6"><c r="A6" t="inlineStr"><is><t>BDM</t></is></c><c r="B6" t="inlineStr"><is><t>Bedminster</t></is></c><c r="C6"><v>2.5</v></c></row>
            </sheetData></worksheet>
            """);
        Part(zip, "xl/worksheets/sheet2.xml", """
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1"><v>7</v></c></row></sheetData></worksheet>
            """);
    }

    internal static void WriteOds(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Part(zip, "mimetype", "application/vnd.oasis.opendocument.spreadsheet");
        Part(zip, "content.xml", """
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"><office:body><office:spreadsheet>
             <table:table table:name="Stations &amp; Stops">
              <table:table-row><table:table-cell office:value-type="string"><text:p>Region stations</text:p></table:table-cell></table:table-row>
              <table:table-row><table:table-cell office:value-type="string"><text:p>Code</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Station Name</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Platforms</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Active</text:p></table:table-cell><table:table-cell/><table:table-cell office:value-type="string"><text:p>Station Name</text:p></table:table-cell></table:table-row>
              <table:table-row><table:table-cell office:value-type="string"><text:p>BRI</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Br<text:span>istol</text:span></text:p></table:table-cell><table:table-cell office:value-type="float" office:value="13"/><table:table-cell office:value-type="boolean" office:boolean-value="true"/><table:table-cell table:formula="of:=[.C3]*2" office:value-type="float" office:value="26"/><table:table-cell office:value-type="string" office:string-value="Local"/></table:table-row>
              <table:table-row><table:table-cell office:value-type="string"><text:p>BTH</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Bath</text:p></table:table-cell><table:table-cell/><table:table-cell office:value-type="boolean" office:boolean-value="false"/><table:table-cell table:formula="of:=[.C4]*2"/><table:table-cell office:value-type="string" office:string-value=""/></table:table-row>
              <table:table-row><table:table-cell table:number-columns-repeated="1000"/></table:table-row>
              <table:table-row table:number-rows-repeated="2"><table:table-cell office:value-type="string"><text:p>BDM</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Bedminster</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="2.5"/><table:table-cell table:number-columns-repeated="3"/></table:table-row>
              <table:table-row table:number-rows-repeated="1000000"><table:table-cell table:number-columns-repeated="1000"/></table:table-row>
             </table:table>
             <table:table table:name="Stations_Stops_Cells"><table:table-row><table:table-cell office:value-type="float" office:value="7"/></table:table-row></table:table>
             <table:table table:name="Repeated"><table:table-row/><table:table-row><table:table-cell table:number-columns-repeated="2" office:value-type="string"><text:p>Title</text:p></table:table-cell></table:table-row><table:table-row><table:table-cell table:number-columns-repeated="2" office:value-type="float" office:value="7"/></table:table-row></table:table>
            </office:spreadsheet></office:body></office:document-content>
            """);
    }

    private static void Part(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }

    private const string Program = """
        Dim db = New Database("Spreadsheet", ReadLine())
        db.Open()
        Print db.Driver
        Print db.SupportsTransactions
        Dim row = New DBQuery("Stations_Stops").Where("Code", "=", New DBValue("BRI"))
        Print db.SelectOne(Of String)(row.Project(Split("Station_Name", ",")))
        Print db.SelectOne(Of Integer)(row.Project(Split("Platforms", ",")))
        Dim cell = New DBQuery("Stations_Stops_Cells").Where("Address", "=", New DBValue("E3"))
        Print db.SelectOne(Of String)(cell.Project(Split("RowTitle", ",")))
        Print db.SelectOne(Of Integer)(cell.Project(Split("Value", ",")))
        Print db.Exists(cell)
        Transaction
            Print db.Count(row)
        End Transaction
        db.Close()
        """;
}
