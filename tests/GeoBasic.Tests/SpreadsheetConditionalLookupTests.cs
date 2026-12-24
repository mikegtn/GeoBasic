using System.IO.Compression;
using System.Xml.Linq;
using GeoBasic.Core;

internal static class SpreadsheetConditionalLookupTests
{
    // B1:B10 holds successive powers of two, so a sum identifies the matched rows.
    private static readonly SpreadsheetCell[] Fixture =
    [
        Value("A1", "Bristol"), Value("A2", "bath"), Value("A3", "Bristol Parkway"), Value("A5", "B*th"), Value("A6", ""),
        Formula("A7", "1/0"), Value("A8", "10"), Value("A9", 10L), Value("A10", true),
        .. Enumerable.Range(0, 10).Select(index => Value("B" + (index + 1), 1L << index)),
        Value("C1", 10L), Value("C2", 20L), Value("C3", 20L), Value("C4", 30L), Value("C6", "x"), Value("C7", -5L),
        Formula("C8", "#N/A"), Value("C9", 2.5),
        Value("E1", 10L), Value("F1", "ten"), Value("G1", 1L), Value("E2", 20L), Value("F2", "twenty"), Value("G2", 2L),
        Value("E3", 20L), Value("F3", "twenty again"), Value("G3", 3L), Value("E4", 30L), Value("G4", 4L),
        Formula("E5", "E4+10"), Value("F5", "forty"), Formula("G5", "1/0"),
        Value("H1", "apple"), Value("I1", 1L), Value("H2", "Banana"), Value("I2", 2L), Value("H3", "cherry"), Value("I3", 3L)
    ];

    internal static void Run()
    {
        Criteria();
        ConditionalAggregates();
        VerticalLookup();
        ExtendedLookup();
        ArrayResults();
        CalculationLimits();
        FormulaNames();
        foreach (string extension in new[] { ".xlsx", ".ods" }) PersistedWorkbook(extension);
        OpenDocumentWildcards();
    }

    private static void Criteria() => Evaluate(
        ("SUMIF(A1:A10,\"bristol\",B1:B10)", 1L),
        ("SUMIF(A1:A10,\"=bristol\",B1:B10)", 1L),
        ("SUMIF(A1:A10,\"<>bristol\",B1:B10)", 1022L),
        ("SUMIF(A1:A10,\"bristol*\",B1:B10)", 5L),
        ("SUMIF(A1:A10,\"*o*w*y\",B1:B10)", 4L),
        ("SUMIF(A1:A10,\"b?th\",B1:B10)", 18L),
        ("SUMIF(A1:A10,\"b~*th\",B1:B10)", 16L),
        ("SUMIF(A1:A10,\"*\",B1:B10)", 183L),
        ("SUMIF(A1:A10,\"<>*\",B1:B10)", 840L),
        ("SUMIF(A1:A10,\"\",B1:B10)", 40L),
        ("SUMIF(A1:A10,\"=\",B1:B10)", 8L),
        ("SUMIF(A1:A10,\"<>\",B1:B10)", 1015L),
        ("SUMIF(A1:A10,10,B1:B10)", 384L),
        ("SUMIF(A1:A10,\"=10\",B1:B10)", 384L),
        ("SUMIF(A1:A10,\"<>10\",B1:B10)", 639L),
        ("SUMIF(A1:A10,\">5\",B1:B10)", 256L),
        ("SUMIF(A1:A10,\">b\",B1:B10)", 23L),
        ("SUMIF(A1:A10,TRUE,B1:B10)", 512L),
        ("SUMIF(A1:A10,\"true\",B1:B10)", 512L),
        ("SUMIF(A1:A10,\"#DIV/0!\",B1:B10)", 64L),
        ("SUMIF(C1:C10,\">=\"&C2)", 70L),
        ("SUMIF(C1:C10,\"<=2.5\")", -2.5),
        ("SUMIF(C1:C10,\"<20\",B1:B10)", 321L),
        // A referenced blank criterion is zero. Blank cells do not equal zero.
        ("COUNTIF(C1:C10,C5)", 0L),
        ("COUNTIF(C1:C10,\"<1\")", 1L),
        ("COUNTIF(A1:A10,1/0)", "#DIV/0!"),
        ($"COUNTIF(A1:A10,\"{new string('a', 255)}*\")", "#VALUE!"),
        ($"COUNTIF(A1:A10,\"{new string('a', 254)}*\")", 0L));

    private static void ConditionalAggregates() => Evaluate(
        ("COUNTIF(A1:A10,\"b*\")", 4L),
        ("COUNTIF(A7,\"<>x\")", 1L),
        ("COUNTIF(A1:A3,\"absent\")", 0L),
        ("AVERAGEIF(C1:C10,20)", 20L),
        ("AVERAGEIF(A1:A10,\"bristol*\",B1:B10)", 2.5),
        ("AVERAGEIF(A1:A10,\"absent\",B1:B10)", "#DIV/0!"),
        ("AVERAGEIF(B1:B10,32,C1:C10)", "#DIV/0!"),
        ("SUMIF(B1:B10,\">0\",C1:C10)", "#N/A"),
        ("SUMIF(B1:B10,\"<=4\",C1:C10)", 50L),
        ("SUMIF(B1:B10,32,C1:C10)", 0L),
        ("SUMIFS(B1:B10,A1:A10,\"b*\",B1:B10,\">1\")", 22L),
        ("SUMIFS(C1:C10,B1:B10,\"<=4\")", 50L),
        ("SUMIFS(C1:C10,B1:B10,\">4\")", "#N/A"),
        ("COUNTIFS(A1:A10,\"b*\",B1:B10,\">1\")", 3L),
        ("COUNTIFS(A1:A10,\"\")", 2L),
        ("AVERAGEIFS(B1:B10,A1:A10,\"b*\",B1:B10,\">2\")", 10L),
        ("AVERAGEIFS(B1:B10,A1:A10,\"absent\")", "#DIV/0!"),
        // SUMIF and AVERAGEIF use the criteria range's shape from the top-left
        // of a referenced value range. The plural forms require equal shapes.
        ("SUMIF(A1:A3,\"*\",B1)", 7L),
        ("SUMIF(A1:A3,\"*\",B1:C1)", 7L),
        ("AVERAGEIF(A1:A3,\"b*h\",B1:B10)", 2L),
        ("SUMIF(A1:A3,\"*\",B1048575)", "#REF!"),
        ("SUMIF({1,2},1,{1;2})", "#VALUE!"),
        ("SUMIF({1,2,1},1,{4,5,6})", 10L),
        ("SUMIFS(B1:B10,A1:A9,\"b*\")", "#VALUE!"),
        ("SUMIFS(B1:B2,A1:B1,\"b*\")", "#VALUE!"),
        ("COUNTIFS(A1:A10,\"b*\",B1:B9,\">1\")", "#VALUE!"),
        ("AVERAGEIFS(B1:B10,A1:A10,\"b*\",B1:B9,\">1\")", "#VALUE!"),
        ("COUNTIF(A1:A10)", "#VALUE!"),
        ("SUMIFS(B1:B10,A1:A10)", "#VALUE!"),
        ("COUNTIFS(A1:A10,\"b*\",B1:B10)", "#VALUE!"),
        ("COUNTIF(Absent!A1:A2,1)", "#REF!"),
        ("SUM(COUNTIF(C1:C10,{10,20}))", 3L),
        ("SUM(SUMIFS(C1:C7,C1:C7,{10;20}))", 50L));

    private static void VerticalLookup() => Evaluate(
        ("VLOOKUP(20,E1:G5,2,FALSE)", "twenty"),
        ("VLOOKUP(40,E1:G5,2,0)", "forty"),
        ("VLOOKUP(20,E1:G5,3,)", 2L),
        ("VLOOKUP(20,E1:G5,3)", 3L),
        ("VLOOKUP(25,E1:G5,3,TRUE)", 3L),
        ("VLOOKUP(5,E1:G5,3)", "#N/A"),
        ("VLOOKUP(99,E1:G4,3)", 4L),
        ("VLOOKUP(25,E1:G5,3,FALSE)", "#N/A"),
        ("VLOOKUP(\"20\",E1:G5,3,FALSE)", "#N/A"),
        ("VLOOKUP(\"BANANA\",H1:I3,2,FALSE)", 2L),
        ("VLOOKUP(\"ch*\",H1:I3,2,FALSE)", 3L),
        ("VLOOKUP(\"blueberry\",H1:I3,2)", 2L),
        ("VLOOKUP(\"b~*th\",A1:B10,2,FALSE)", 16L),
        ("VLOOKUP(30,E1:G5,2,FALSE)", 0L),
        ("VLOOKUP(0,C1:C10,1,FALSE)", "#N/A"),
        ("VLOOKUP(2.5,C1:C10,1,FALSE)", 2.5),
        ("VLOOKUP(40,E1:G5,3,FALSE)", "#DIV/0!"),
        ("VLOOKUP(1/0,E1:G5,3,FALSE)", "#DIV/0!"),
        ("VLOOKUP(20,E1:G5,0,FALSE)", "#VALUE!"),
        ("VLOOKUP(20,E1:G5,4,FALSE)", "#REF!"),
        ("VLOOKUP(2,{1,\"one\";2,\"two\"},2,FALSE)", "two"),
        ("SUM(VLOOKUP(10,E1:G5,{1,3},FALSE))", 11L),
        ("VLOOKUP(20,E1:G5)", "#VALUE!"));

    private static void ExtendedLookup() => Evaluate(
        ("XLOOKUP(20,E1:E5,F1:F5)", "twenty"),
        ("_xlfn.XLOOKUP(20,E1:E5,F1:F5)", "twenty"),
        ("COM.MICROSOFT.XLOOKUP(20,E1:E5,F1:F5)", "twenty"),
        ("XLOOKUP(20,E1:E5,F1:F5,,0,-1)", "twenty again"),
        ("XLOOKUP(\"twenty\",F1:F5,E1:E5)", 20L),
        ("XLOOKUP(25,E1:E5,F1:F5)", "#N/A"),
        ("XLOOKUP(25,E1:E5,F1:F5,\"none\")", "none"),
        ("XLOOKUP(20,E1:E5,F1:F5,1/0)", "twenty"),
        ("XLOOKUP(25,E1:E5,F1:F5,1/0)", "#DIV/0!"),
        ("XLOOKUP(25,E1:E5,F1:F5,,-1)", "twenty"),
        ("XLOOKUP(25,E1:E5,G1:G5,,-1,-1)", 3L),
        ("XLOOKUP(25,E1:E5,G1:G5,,1)", 4L),
        ("XLOOKUP(5,E1:E5,G1:G5,,-1)", "#N/A"),
        ("XLOOKUP(50,E1:E5,G1:G5,\"high\",1)", "high"),
        ("XLOOKUP(5,C1:C10,B1:B10,,-1)", 256L),
        ("XLOOKUP(5,C1:C10,B1:B10,,1)", 1L),
        ("XLOOKUP(\"ch*\",H1:H3,I1:I3)", "#N/A"),
        ("XLOOKUP(\"ch*\",H1:H3,I1:I3,,2)", 3L),
        ("XLOOKUP(20,E1:E5,F1:F5,,2)", "twenty"),
        ("XLOOKUP(30,E1:E5,G1:G5,,0,2)", 4L),
        ("XLOOKUP(20,{30,20,10},{1,2,3},,0,-2)", 2L),
        ("XLOOKUP(20,E1:E5,F1:F5,,3)", "#VALUE!"),
        ("XLOOKUP(20,E1:E5,F1:F5,,0,0)", "#VALUE!"),
        ("XLOOKUP(\"ch*\",H1:H3,I1:I3,,2,2)", "#VALUE!"),
        ("XLOOKUP(20,E1:E5,F1:F4)", "#VALUE!"),
        ("XLOOKUP(20,E1:F5,F1:F5)", "#VALUE!"),
        ("XLOOKUP(20,E1:E5)", "#VALUE!"),
        ("XLOOKUP(,E1:E5,F1:F5)", "#VALUE!"),
        ("XLOOKUP(D1,C1:C10,B1:B10)", 16L),
        ("XLOOKUP(30,E1:E5,F1:F5)", 0L),
        ("XLOOKUP(64,B1:B10,A1:A10)", "#DIV/0!"),
        ("XLOOKUP(1/0,E1:E5,F1:F5,0)", "#DIV/0!"),
        ("SUM(XLOOKUP(20,E1:E5,E1:G5))", 22L),
        ("XLOOKUP(20,E1:E5,F1:G5)", "twenty"),
        ("SUM(XLOOKUP({10,30},E1:E5,G1:G5))", 5L),
        ("SUM(XLOOKUP({10,30},E1:E5,F1:G5))", "#VALUE!"),
        // Omitted arguments remain invalid for the other functions.
        ("SUM(1,)", "#VALUE!"),
        ("IF(TRUE,1,)", "#VALUE!"),
        ("COUNTIF(A1:A3,)", "#VALUE!"));

    private static void ArrayResults()
    {
        SpreadsheetArrayFormula[] arrays =
        [
            Array("K1:K4", "COUNTIF(C1:C4,C1:C4)"),
            Array("L1:M1", "XLOOKUP(20,E1:E5,F1:G5)"),
            Array("L2:L4", "XLOOKUP(2,{1,2},E1:F3)"),
            Array("N1:N3", "VLOOKUP(E1:E3+1,E1:G4,3)"),
            Array("O1:O3", "XLOOKUP({10;11;30},E1:E4,G1:G4,\"none\")"),
            Array("P1:P2", "SUMIFS(B1:B4,C1:C4,{10;20},B1:B4,\"<4\")")
        ];
        foreach (bool ods in new[] { false, true })
        {
            var sheet = new SpreadsheetSheet("Main", Fixture)
            {
                ArrayFormulas = arrays.Select(array => array with { Formula = SpreadsheetWorkbookWriter.NormalizeFormula(array.Formula, ods) }).ToArray()
            };
            var output = SpreadsheetFormulaEvaluator.Recalculate([sheet])[0];
            void Expect(string range, params object[] expected)
            {
                var area = SpreadsheetRange.Parse(range);
                var actual = output.Cells.Where(cell => area.Contains(cell.Row, cell.Column)).Select(cell => cell.Value.Value.Value).ToArray();
                Check(actual.SequenceEqual(expected), $"{range}: expected {string.Join(", ", expected)}, got {string.Join(", ", actual)}.");
            }
            Expect("K1:K4", 1L, 2L, 2L, 1L);
            Expect("L1:M1", "twenty", 2L);
            Expect("L2:L4", "ten", "twenty", "twenty again");
            Expect("N1:N3", 1L, 3L, 3L);
            Expect("O1:O3", 1L, "none", 4L);
            Expect("P1:P2", 1L, 2L);
        }
    }

    private static void CalculationLimits()
    {
        Evaluate(
            ("COUNTIF(A1:A100001,\"x\")", "#VALUE!"),
            ("VLOOKUP(20,E1:G50000,3,FALSE)", "#VALUE!"),
            ("XLOOKUP(20,E1:E100001,F1:F100001)", "#VALUE!"),
            // Every array criterion is another pass and uses the shared budget.
            ("SUM(COUNTIF(SEQUENCE(3000,1),SEQUENCE(3000,1)))", "#VALUE!"));
        // A lookup charges its key column and result rather than its whole table.
        var cells = Enumerable.Range(1, 1000).Select(row => new SpreadsheetCell(row, 30, new(new DatabaseValue((long)row), "Integer")))
            .Concat(Enumerable.Range(1, 1000).Select(row => new SpreadsheetCell(row, 60,
                new(new DatabaseValue(null), "Null", $"VLOOKUP({row},AD1:BC1000,1,FALSE)")))).ToArray();
        var output = SpreadsheetFormulaEvaluator.Recalculate([new("Large", cells)])[0];
        Check(output.Cells.Where(cell => cell.Column == 60).All(cell => Equals(cell.Value.Value.Value, (long)cell.Row)),
            "Wide lookup tables must remain within the calculation budget.");
        // A formula within its own criteria range is circular.
        var cyclic = SpreadsheetFormulaEvaluator.Recalculate([new("Main", [Formula("A1", "IFERROR(COUNTIF(A1:A3,1),5)")])])[0];
        Check(Equals(cyclic.Cells[0].Value.Value.Value, "#REF!"), "A circular criteria range must be reported.");
    }

    private static void FormulaNames()
    {
        // Newer functions have reserved names inside each file format.
        Normalize("=XLOOKUP(A1,B1:B2,C1:C2,,-1)", "_xlfn.XLOOKUP(A1,B1:B2,C1:C2,,-1)",
            "of:=COM.MICROSOFT.XLOOKUP([.A1];[.B1:.B2];[.C1:.C2];;-1)");
        Normalize("_xlfn.XLOOKUP(A1,B1:B2,C1:C2)&\"XLOOKUP(\"", "_xlfn.XLOOKUP(A1,B1:B2,C1:C2)&\"XLOOKUP(\"",
            "of:=COM.MICROSOFT.XLOOKUP([.A1];[.B1:.B2];[.C1:.C2])&\"XLOOKUP(\"");
        Normalize("of:=COM.MICROSOFT.XLOOKUP([.A1];[.B1:.B2];[.C1:.C2])", "_xlfn.XLOOKUP(A1,B1:B2,C1:C2)",
            "of:=COM.MICROSOFT.XLOOKUP([.A1];[.B1:.B2];[.C1:.C2])");
        Normalize("of:=xlookup([.A1];[.B1:.B2];[.C1:.C2])", "_xlfn.XLOOKUP(A1,B1:B2,C1:C2)",
            "of:=COM.MICROSOFT.XLOOKUP([.A1];[.B1:.B2];[.C1:.C2])");
        Normalize("=SEQUENCE(2,1)&concat(A1,\"CONCAT(\")", "_xlfn.SEQUENCE(2,1)&_xlfn.CONCAT(A1,\"CONCAT(\")",
            "of:=COM.MICROSOFT.SEQUENCE(2;1)&COM.MICROSOFT.CONCAT([.A1];\"CONCAT(\")");
        Normalize("of:=COM.MICROSOFT.CONCAT([.A1];_xlfn.SEQUENCE(2))", "_xlfn.CONCAT(A1,_xlfn.SEQUENCE(2))",
            "of:=COM.MICROSOFT.CONCAT([.A1];COM.MICROSOFT.SEQUENCE(2))");
        Normalize("CONCATENATE(A1,A2)", "CONCATENATE(A1,A2)", "of:=CONCATENATE([.A1];[.A2])");
        Normalize("SUM('XLOOKUP('!A1)", "SUM('XLOOKUP('!A1)", "of:=SUM([$'XLOOKUP('.A1])");
        Normalize("SUMIF(A1:A2,\"<>a;b\",B1:B2)", "SUMIF(A1:A2,\"<>a;b\",B1:B2)", "of:=SUMIF([.A1:.A2];\"<>a;b\";[.B1:.B2])");
    }

    private static void Normalize(string formula, string xlsx, string ods)
    {
        foreach (var (expected, isOds) in new[] { (xlsx, false), (ods, true) })
        {
            string actual = SpreadsheetWorkbookWriter.NormalizeFormula(formula, isOds);
            Check(actual == expected, $"{formula}: expected {expected}, got {actual}.");
        }
    }

    private static void PersistedWorkbook(string extension)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-conditional-lookup-");
        try
        {
            string path = Path.Combine(directory.FullName, "workbook" + extension);
            (string Address, string Formula, object Initial, object Changed)[] formulas =
            [
                ("D1", "=SUMIF(A1:A5,\"B*\",B1:B5)", 7L, 17L),
                ("D2", "=SUMIFS(B1:B5,A1:A5,\"<>Bath\",B1:B5,\">1\")", 9L, 20L),
                ("D3", "=COUNTIF(A1:A5,\"\")", 1L, 1L),
                ("D4", "=COUNTIFS(A1:A5,\"B*\",B1:B5,\">=2\")", 2L, 3L),
                ("D5", "=AVERAGEIF(A1:A5,\"Bath\",B1:B5)", 2L, 2L),
                ("D6", "=AVERAGEIFS(B1:B5,A1:A5,\"York\")", "#DIV/0!", "#DIV/0!"),
                ("D7", "=VLOOKUP(\"Bristol\",A1:B5,2,FALSE)", 1L, 11L),
                ("D8", "=XLOOKUP(\"York\",A1:A5,B1:B5,\"R&D <none>\")", "R&D <none>", "R&D <none>"),
                ("D9", "=XLOOKUP(3,B1:B5,A1:A5,,-1)", "Bath", "Bath"),
                ("D10", "=SUMIFS(B1:B5,A1:A4,\"B*\")", "#VALUE!", "#VALUE!"),
                ("D11", "=VLOOKUP(\"York\",A1:B5,2,FALSE)", "#N/A", "#N/A"),
                ("D12", "=CONCAT(A1,\"-\",B1)", "Bristol-1", "Bristol-11"),
                ("D13", "=SUM(SEQUENCE(B1,1))", 1L, 66L)
            ];
            using (var db = DatabaseDrivers.Open("Spreadsheet", path))
            {
                db.BeginTransaction();
                foreach (var (address, value) in new (string, object)[] { ("A1", "Bristol"), ("B1", 1L), ("A2", "Bath"), ("B2", 2L),
                    ("B3", 0L), ("A4", "Barry"), ("B4", 4L), ("A5", "Exeter"), ("B5", 5L) })
                    Insert(db, address, "Value", value);
                foreach (var item in formulas) Insert(db, item.Address, "Formula", item.Formula);
                ((ISpreadsheetDatabaseConnection)db).SetArrayFormula("Sheet1", "F1:G1", "=XLOOKUP(\"Bath\",A1:A5,A1:B5)");
                db.CommitTransaction();
                Verify(db, item => item.Initial);
            }

            // The stored caches and native names are visible without recalculation.
            var stored = SpreadsheetWorkbookReader.Read(path).Single();
            string prefix = extension == ".ods" ? "COM.MICROSOFT." : "_xlfn.";
            foreach (var item in formulas)
            {
                var coordinate = SpreadsheetCoordinates.ParseAddress(item.Address);
                var cell = stored.Cells.Single(cell => (cell.Row, cell.Column) == coordinate).Value;
                Check(Equals(cell.Value.Value, item.Initial), $"{extension} {item.Address}: cached {cell.Value.Value}, expected {item.Initial}.");
                foreach (string name in new[] { "XLOOKUP(", "CONCAT(", "SEQUENCE(" })
                    if (item.Formula.Contains(name, StringComparison.Ordinal))
                        Check(cell.Formula!.Contains(prefix + name, StringComparison.Ordinal), $"{extension} stored {cell.Formula}.");
            }
            Check(stored.ArrayFormulas.Single().Formula.Contains(prefix + "XLOOKUP(", StringComparison.Ordinal), "Array formulas use the native name.");

            using (var db = DatabaseDrivers.Open("Spreadsheet", path))
            {
                Verify(db, item => item.Initial);
                Update(db, "B1", 11L);
                Verify(db, item => item.Changed);
            }
            using (var db = DatabaseDrivers.Open("Spreadsheet", path)) Verify(db, item => item.Changed);

            void Verify(IDatabaseConnection db, Func<(string Address, string Formula, object Initial, object Changed), object> expected)
            {
                foreach (var item in formulas)
                    Check(Equals(Read(db, item.Address), expected(item)), $"{extension} {item.Formula}: expected {expected(item)}, got {Read(db, item.Address)}.");
                Check(Equals(Read(db, "F1"), "Bath") && Equals(Read(db, "G1"), 2L), "An array lookup returns the matching row.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    // An ODS file states how its criteria are matched. Without the setting,
    // other applications can treat '*' and '?' as ordinary characters.
    private static void OpenDocumentWildcards()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-ods-wildcards-");
        try
        {
            string path = Path.Combine(directory.FullName, "workbook.ods");
            using (var db = DatabaseDrivers.Open("Spreadsheet", path))
                ((ISpreadsheetDatabaseConnection)db).CreateWorksheet("Second", ["Name"]);
            using var package = ZipFile.OpenRead(path);
            using var content = package.GetEntry("content.xml")!.Open();
            XNamespace table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
            var tables = XDocument.Load(content).Descendants(table + "table").ToArray();
            var settings = tables[0].Parent!.Elements().First();
            Check(tables.Length == 2 && settings.Name == table + "calculation-settings" &&
                (string?)settings.Attribute(table + "use-wildcards") == "true" &&
                (string?)settings.Attribute(table + "use-regular-expressions") == "false",
                "A new ODS workbook must declare wildcard matching before its tables.");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static object? Read(IDatabaseConnection db, string address) => db.Select(new DatabaseQuery("Sheet1_Cells")
        .Where("Address", "=", new DatabaseValue(address)).Project(["Value"])).Single().Values[0].Value;
    private static void Insert(IDatabaseConnection db, string address, string column, object value) =>
        db.Insert("Sheet1_Cells", new Dictionary<string, DatabaseValue> { ["Address"] = new(address), [column] = new(value) });
    private static void Update(IDatabaseConnection db, string address, object value) =>
        db.Update(new DatabaseQuery("Sheet1_Cells").Where("Address", "=", new DatabaseValue(address)),
            new Dictionary<string, DatabaseValue> { ["Value"] = new(value) });

    // Each case is calculated in both its Excel and its OpenFormula representation.
    private static void Evaluate(params (string Formula, object Expected)[] cases)
    {
        var failures = new List<string>();
        foreach (bool ods in new[] { false, true })
        {
            var cells = Fixture.Concat(cases.Select((item, index) => new SpreadsheetCell(index + 1, 50,
                new(new DatabaseValue(null), "Null", SpreadsheetWorkbookWriter.NormalizeFormula(item.Formula, ods))))).ToArray();
            var results = SpreadsheetFormulaEvaluator.Recalculate([new("Main", cells)])[0].Cells.Where(cell => cell.Column == 50).ToArray();
            for (int i = 0; i < cases.Length; i++)
            {
                var actual = results[i].Value;
                bool error = cases[i].Expected is string text && text.StartsWith('#');
                if (!Equals(actual.Value.Value, cases[i].Expected) || (actual.Kind == "Error") != error)
                    failures.Add($"{actual.Formula}: expected {cases[i].Expected}, got {actual.Value.Value} ({actual.Kind}).");
            }
        }
        Check(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static SpreadsheetCell Value(string address, object value) => Cell(address, new(new DatabaseValue(value), new DatabaseValue(value).Kind));
    private static SpreadsheetCell Formula(string address, string formula) => Cell(address, new(new DatabaseValue(null), "Null", formula));
    private static SpreadsheetCell Cell(string address, SpreadsheetValue value)
    {
        var (row, column) = SpreadsheetCoordinates.ParseAddress(address);
        return new(row, column, value);
    }
    private static SpreadsheetArrayFormula Array(string address, string formula) => new(SpreadsheetRange.Parse(address), formula);
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
