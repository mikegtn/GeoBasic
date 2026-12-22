using System.IO.Compression;
using GeoBasic.Core;

internal static class SpreadsheetAdvancedFormulaTests
{
    internal static void Run()
    {
        Translation();
        Matrices();
        NumericMatrixKernels();
        SingleArraySheets();
        NativeWorkbooks();
    }

    private static void SingleArraySheets()
    {
        var array = new SpreadsheetSheet("ArrayOnly", []) { ArrayFormulas = [Array("B3:C4", "SEQUENCE(2,2,10,2)")] };
        var external = new SpreadsheetSheet("External", [Formula(1, 1, "ArrayOnly!C4+1")]);
        var output = SpreadsheetFormulaEvaluator.Recalculate([external, array]);
        Expect(output[0], "A1", 17L, "ArrayOnly!C4+1");
        Expect(output[1], "B3", 10L, "SEQUENCE(2,2,10,2)");
        Expect(output[1], "C4", 16L);
        Check(output[1].Cells.Select(cell => (cell.Row, cell.Column)).SequenceEqual([(3, 2), (3, 3), (4, 2), (4, 3)]),
            "Array-only output preserves row-major order.");

        var sparse = array with { Cells = [Number(9, 1, 99), Number(4, 3, 1), Formula(1, 1, "C4+1")] };
        var calculated = SpreadsheetFormulaEvaluator.Recalculate([sparse])[0];
        Expect(calculated, "A1", 17L, "C4+1");
        Expect(calculated, "C4", 16L);
        Expect(calculated, "A9", 99L);
        Check(calculated.Cells.Count == 6, "Array ranges overwrite their existing members without adding duplicate cells.");

        var cyclic = array with { ArrayFormulas = [Array("B3:C4", "IFERROR(C4+1,99)")] };
        var cycle = SpreadsheetFormulaEvaluator.Recalculate([cyclic])[0];
        Expect(cycle, "B3", "#REF!", "IFERROR(C4+1,99)", "Error");
        Expect(cycle, "C4", "#REF!", kind: "Error");

        var overlap = array with { ArrayFormulas = [Array("A1:B2", "1"), Array("B2:C3", "2")] };
        try
        {
            SpreadsheetFormulaEvaluator.Recalculate([overlap]);
            throw new InvalidOperationException("Expected overlapping array formulas to be rejected.");
        }
        catch (InvalidOperationException error) when (error.Message == "Workbook array formula ranges overlap.") { }

        var large = new SpreadsheetSheet("Large", []) { ArrayFormulas = [Array("A1:A20000", "SEQUENCE(20000,1)")] };
        SpreadsheetFormulaEvaluator.Recalculate([large]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = SpreadsheetFormulaEvaluator.Recalculate([large])[0];
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(result.Cells.Count == 20_000 && bytes < 7_000_000, $"Array recalculation allocated {bytes:N0} bytes.");
    }

    private static void Translation()
    {
        Check(SpreadsheetFormulaCopy.Translate("SUM(A1:B2)+$A1+A$1+$A$1+'A1 sheet'!C3&\"A1\"", 2, 1) ==
            "SUM(B3:C4)+$A3+B$1+$A$1+'A1 sheet'!D5&\"A1\"", "Excel relative, absolute, sheet and literal references.");
        Check(SpreadsheetFormulaCopy.Translate("LOG10(A1)+'O''Brien'!B2+1E10", 1, 1) ==
            "LOG10(B2)+'O''Brien'!C3+1E10", "Excel function names, quoted sheet names and scientific notation.");
        Check(SpreadsheetFormulaCopy.Translate("of:=SUM([.A1:.B2];[$'Other.sheet'.$A1];[.A$1];\"A1\")", 2, 1) ==
            "of:=SUM([.B3:.C4];[$'Other.sheet'.$A3];[.B$1];\"A1\")", "OpenFormula relative and absolute references.");
        Check(SpreadsheetFormulaCopy.Translate("SUM(A1:B2)+XFD1", -1, 1) == "SUM(#REF!)+#REF!", "Out-of-range copied references.");
        Check(SpreadsheetWorkbookWriter.NormalizeFormula("MMULT({1,2;3,4},{5;6})", true) ==
            "of:=MMULT({1;2|3;4};{5|6})", "Excel to OpenFormula matrix separators.");
        Check(SpreadsheetWorkbookWriter.NormalizeFormula("of:=MMULT({1;2|3;4};{5|6})", false) ==
            "MMULT({1,2;3,4},{5;6})", "OpenFormula to Excel matrix separators.");
    }

    private static void Matrices()
    {
        var sheet = new SpreadsheetSheet("Main", [
            Number(1, 1, 2), Number(2, 1, 4), Number(3, 1, 0),
            Formula(1, 7, "SUM(B1:B3)"), Formula(2, 7, "SUMPRODUCT(A1:A2,B1:B2)"),
            Formula(3, 7, "INDEX(B1:B3,2)"), Formula(4, 7, "MATCH(4,A1:A3,0)"),
            Formula(5, 7, "F2+1"), Formula(6, 7, "SUM(D1:E2)"),
        ])
        {
            ArrayFormulas = [
                Array("B1:B3", "A1:A3*2"),
                Array("C1:C3", "IFERROR(8/A1:A3,99)"),
                Array("D1:E2", "MMULT({1,2;3,4},{2,0;0,3})"),
                Array("F1:F2", "SEQUENCE(2,1,10,3)"),
                Array("H1:I1", "TRANSPOSE(A1:A2)"),
                Array("J1:J2", "J2+1"),
                Array("K1:K3", "of:={1|2}"),
                Array("L1:L3", "1/A1:A3"),
                Array("M1:M3", "IF(A1:A3=0,0,1/A1:A3)"),
                Array("N1:N2", "MMULT({1,\"x\";2,3},{1;2})"),
                Array("O1", "MMULT({\"x\",2},{#N/A;3})"),
                Array("P1", "MMULT({1E308},{2})")
            ]
        };
        var output = SpreadsheetFormulaEvaluator.Recalculate([sheet])[0];
        Expect(output, "B1", 4L, "A1:A3*2");
        Expect(output, "B2", 8L);
        Expect(output, "B3", 0L);
        Expect(output, "C3", 99L);
        Expect(output, "D1", 2L, "MMULT({1,2;3,4},{2,0;0,3})");
        Expect(output, "E1", 6L);
        Expect(output, "D2", 6L);
        Expect(output, "E2", 12L);
        Expect(output, "F2", 13L);
        Expect(output, "H1", 2L, "TRANSPOSE(A1:A2)");
        Expect(output, "I1", 4L);
        Expect(output, "G1", 12L, "SUM(B1:B3)");
        Expect(output, "G2", 40L, "SUMPRODUCT(A1:A2,B1:B2)");
        Expect(output, "G3", 8L, "INDEX(B1:B3,2)");
        Expect(output, "G4", 2L, "MATCH(4,A1:A3,0)");
        Expect(output, "G5", 14L, "F2+1");
        Expect(output, "G6", 26L, "SUM(D1:E2)");
        Expect(output, "J1", "#REF!", "J2+1", "Error");
        Expect(output, "J2", "#REF!", kind: "Error");
        Expect(output, "K2", 2L);
        Expect(output, "K3", "#N/A", kind: "Error");
        Expect(output, "L1", 0.5, "1/A1:A3");
        Expect(output, "L3", "#DIV/0!", kind: "Error");
        Expect(output, "M1", 0.5, "IF(A1:A3=0,0,1/A1:A3)");
        Expect(output, "M3", 0L);
        Expect(output, "N1", "#VALUE!", "MMULT({1,\"x\";2,3},{1;2})", "Error");
        Expect(output, "N2", 8L);
        Expect(output, "O1", "#N/A", "MMULT({\"x\",2},{#N/A;3})", "Error");
        Expect(output, "P1", "#NUM!", "MMULT({1E308},{2})", "Error");
    }

    private static void NumericMatrixKernels()
    {
        const string broadcast = "SEQUENCE(2,1,1,2)+SEQUENCE(1,3,10,10)";
        const string selected = "IF(SEQUENCE(2,1)=1,A4,SEQUENCE(2,1,1,2))";
        const string comparison = "SEQUENCE(2,1,0,1)>0";
        const string divide = "1/(-SEQUENCE(2,1,0,-1))";
        const string overflow = "IFERROR(SEQUENCE(3,1,1E308,1E308),99)";
        const string multiply = "MMULT(SEQUENCE(2,1,1E308,-1E308),SEQUENCE(1,2,2,-1))";
        const string integers = "SEQUENCE(1,2,-9223372036854775808,18446744073709551616)";
        var sheet = new SpreadsheetSheet("Numeric", [Number(4, 1, 9_007_199_254_740_993L)])
        {
            ArrayFormulas = [
                Array("A1:C2", broadcast), Array("D1:D2", selected), Array("E1:E2", comparison),
                Array("F1:F2", divide), Array("G1:G3", overflow), Array("H1:I2", multiply),
                Array("J1:K1", integers), Array("L1:L3", "TRANSPOSE(SEQUENCE(1,2,0.5,0.5))"),
                Array("M1:N2", "SEQUENCE(2,2)+SEQUENCE(1,3)")
            ]
        };
        var output = SpreadsheetFormulaEvaluator.Recalculate([sheet])[0];
        Expect(output, "A1", 11L, broadcast, "Integer");
        Expect(output, "C2", 33L);
        Expect(output, "D1", 9_007_199_254_740_993L, selected, "Integer");
        Expect(output, "D2", 3L);
        Expect(output, "E1", false, comparison, "Boolean");
        Expect(output, "E2", true, kind: "Boolean");
        Expect(output, "F1", "#DIV/0!", divide, "Error");
        Expect(output, "F2", 1L, kind: "Integer");
        Expect(output, "G1", 1E308, overflow, "Double");
        Expect(output, "G2", 99L);
        Expect(output, "G3", 99L);
        Expect(output, "H1", "#NUM!", multiply, "Error");
        Expect(output, "I1", 1E308, kind: "Double");
        Expect(output, "H2", 0L);
        Expect(output, "I2", 0L);
        Expect(output, "J1", long.MinValue, integers, "Integer");
        Expect(output, "K1", 9223372036854775808d, kind: "Double");
        Expect(output, "L1", 0.5, "TRANSPOSE(SEQUENCE(1,2,0.5,0.5))", "Double");
        Expect(output, "L2", 1L, kind: "Integer");
        Expect(output, "L3", "#N/A", kind: "Error");
        Expect(output, "M1", "#VALUE!", "SEQUENCE(2,2)+SEQUENCE(1,3)", "Error");

        // Temporary matrices in a numeric expression should occupy a compact
        // buffer. The final snapshot still contains independently readable cells.
        const string expression = "IF(SEQUENCE(20000,1)<=10000,SEQUENCE(20000,1)*3,SEQUENCE(20000,1)*2)";
        var large = new SpreadsheetSheet("Large", []) { ArrayFormulas = [Array("A1:A20000", expression)] };
        SpreadsheetFormulaEvaluator.Recalculate([large]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = SpreadsheetFormulaEvaluator.Recalculate([large])[0];
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(result.Cells.Count == 20_000 && bytes < 4_500_000, $"Numeric matrix recalculation allocated {bytes:N0} bytes.");
        Expect(result, "A1", 3L, expression);
        Expect(result, "A10000", 30_000L);
        Expect(result, "A10001", 20_002L);
        Expect(result, "A20000", 40_000L);
    }

    private static void NativeWorkbooks()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-native-formulas-");
        try
        {
            string xlsx = Path.Combine(directory.FullName, "shared.xlsx");
            SpreadsheetDatabaseTests.WriteXlsx(xlsx);
            ReplacePart(xlsx, "xl/worksheets/sheet1.xml", """
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData>
                    <row r="1"><c r="A1"><v>2</v></c><c r="B1"><f t="shared" si="0" ref="B1:C2">$A1+A$1</f><v>0</v></c>
                      <c r="C1"><f t="shared" si="0"/><v>0</v></c><c r="D1"><f t="array" ref="D1:E1">TRANSPOSE(A1:A2)</f><v>0</v></c></row>
                    <row r="2"><c r="A2"><v>5</v></c><c r="B2"><f t="shared" si="0"/><v>0</v></c>
                      <c r="C2"><f t="shared" si="0"/><v>0</v></c><c r="D2"><f>E1+1</f><v>0</v></c></row>
                  </sheetData>
                </worksheet>
                """);
            var workbook = SpreadsheetFormulaEvaluator.Recalculate(SpreadsheetWorkbookReader.Read(xlsx))[0];
            Check(workbook.ArrayFormulas.Single().Range.Address == "D1:E1", "XLSX native array reference.");
            Expect(workbook, "B1", 4L, "$A1+A$1");
            Expect(workbook, "C1", 6L, "$A1+B$1");
            Expect(workbook, "B2", 7L, "$A2+A$1");
            Expect(workbook, "C2", 9L, "$A2+B$1");
            Expect(workbook, "D1", 2L, "TRANSPOSE(A1:A2)");
            Expect(workbook, "E1", 5L);
            Expect(workbook, "D2", 6L, "E1+1");

            string ods = Path.Combine(directory.FullName, "matrix.ods");
            SpreadsheetDatabaseTests.WriteOds(ods);
            ReplacePart(ods, "content.xml", """
                <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                  xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0">
                  <office:body><office:spreadsheet><table:table table:name="Main">
                    <table:table-row table:number-rows-repeated="2">
                      <table:table-cell office:value-type="float" office:value="3"/>
                      <table:table-cell table:number-columns-repeated="2" table:formula="of:=[.A1]+1" office:value-type="float" office:value="0"/>
                    </table:table-row>
                    <table:table-row><table:table-cell table:formula="of:=TRANSPOSE([.A1:.B1])" table:number-matrix-rows-spanned="2"
                         table:number-matrix-columns-spanned="1" office:value-type="float" office:value="0"/>
                      <table:table-cell table:formula="of:=[.A4]+1" office:value-type="float" office:value="0"/></table:table-row>
                    <table:table-row><table:covered-table-cell office:value-type="float" office:value="999"/></table:table-row>
                  </table:table></office:spreadsheet></office:body>
                </office:document-content>
                """);
            var imported = SpreadsheetWorkbookReader.Read(ods);
            Check(imported[0].ArrayFormulas.Single().Range.Address == "A3:A4", "ODS native matrix span.");
            Expect(imported[0], "A4", 999L);
            var openFormula = SpreadsheetFormulaEvaluator.Recalculate(imported)[0];
            Expect(openFormula, "B1", 4L, "of:=[.A1]+1");
            Expect(openFormula, "C1", 5L, "of:=[.B1]+1");
            Expect(openFormula, "B2", 4L, "of:=[.A2]+1");
            Expect(openFormula, "C2", 5L, "of:=[.B2]+1");
            Expect(openFormula, "A3", 3L, "of:=TRANSPOSE([.A1:.B1])");
            Expect(openFormula, "A4", 4L);
            Expect(openFormula, "B3", 5L, "of:=[.A4]+1");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void ReplacePart(string path, string part, string xml)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        zip.GetEntry(part)!.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(part).Open());
        writer.Write(xml);
    }

    private static SpreadsheetCell Number(int row, int column, long number) => new(row, column, new(new DatabaseValue(number), "Integer"));
    private static SpreadsheetCell Formula(int row, int column, string formula) => new(row, column, new(new DatabaseValue(null), "Null", formula));
    private static SpreadsheetArrayFormula Array(string address, string formula) => new(SpreadsheetRange.Parse(address), formula);
    private static void Expect(SpreadsheetSheet sheet, string address, object expected, string? formula = null, string? kind = null)
    {
        var coordinate = SpreadsheetCoordinates.ParseAddress(address);
        var actual = sheet.Cells.Single(cell => cell.Row == coordinate.Row && cell.Column == coordinate.Column).Value;
        Check(Equals(actual.Value.Value, expected) && actual.Formula == formula && (kind is null || actual.Kind == kind),
            $"{address}: expected {expected} ({formula}), got {actual.Value.Value} ({actual.Formula}).");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
