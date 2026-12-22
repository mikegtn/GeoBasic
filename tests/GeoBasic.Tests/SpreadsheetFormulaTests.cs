using GeoBasic.Core;

internal static class SpreadsheetFormulaTests
{
    internal static void Run()
    {
        var sheet = new SpreadsheetSheet("Main", [
            Number(1, 1, 2), Number(2, 1, 3), Text(3, 1, "ignored"),
            Formula(1, 2, "A1+A2*2"), Formula(2, 2, "=SUM(A1:A3)"),
            Formula(3, 2, "of:=AVERAGE([.A1:.A2])"), Formula(4, 2, "MAX(A1:A2,10)-MIN(A1:A2)"),
            Formula(5, 2, "IF(A1<A2,\"yes\",1/0)"), Formula(6, 2, "IF(FALSE,1/0,TRUE)"),
            Formula(7, 2, "AND(A1<3,NOT(FALSE),OR(FALSE,TRUE))"),
            Formula(8, 2, "ROUND(10/3,2)"), Formula(9, 2, "ABS(-4)"),
            Formula(10, 2, "'Other sheet'!$A$1 + B1"),
            Formula(11, 2, "of:=['Other sheet'.A1]+[.B2]"),
            Formula(12, 2, "COUNT(A1:A4)"), Formula(13, 2, "COUNTA(A1:A4)"),
            Formula(14, 2, "A1&\"-\"&A2"), Formula(15, 2, "SUM(A1:A1048576)"),
            Formula(16, 2, "1/0"), Formula(17, 2, "B16+1"),
            Formula(18, 2, "MISSING(A1)"), Formula(19, 2, "Absent!A1"),
            Formula(20, 2, "SUM(A1:A2"), Formula(21, 2, "B22+1"), Formula(22, 2, "B21+1"),
            Formula(23, 2, "IFERROR(1/0,42)"), Formula(24, 2, "=A100"),
            Formula(25, 2, "SUM('Other sheet'!A1:A2)"),
            Formula(26, 2, "of:=SUM(['Other sheet'.A1:.A2])"),
            Formula(27, 2, "3^2+50%"), Formula(28, 2, "SUM(A1,A2);"),
            Formula(29, 2, "#REF!"), Formula(30, 2, "LEN(\"a\"\"b\")"),
            Formula(31, 2, "of:=IF([.A1]=2;\"ok\";\"no\")"),
            Formula(32, 2, "IFERROR(B33,1)"), Formula(33, 2, "B32"),
            Formula(34, 2, "IFERROR(B32,5)"), Formula(35, 2, "'Other sheet'!$A$2"),
            Formula(36, 2, "OF:=SUM([.A1:.A2])")
        ]);
        var other = new SpreadsheetSheet("Other sheet", [Formula(1, 1, "Main!B1*2"), Number(2, 1, 7)]);
        var calculated = SpreadsheetFormulaEvaluator.Recalculate([sheet, other]);
        var values = calculated[0].Cells.Where(cell => cell.Column == 2).ToDictionary(cell => cell.Row, cell => cell.Value);
        Check(values, 1, 8L, "Integer");
        Check(values, 2, 5L, "Integer");
        Check(values, 3, 2.5, "Double");
        Check(values, 4, 8L, "Integer");
        Check(values, 5, "yes", "String");
        Check(values, 6, true, "Boolean");
        Check(values, 7, true, "Boolean");
        Check(values, 8, 3.33, "Double");
        Check(values, 9, 4L, "Integer");
        Check(values, 10, 24L, "Integer");
        Check(values, 11, 21L, "Integer");
        Check(values, 12, 2L, "Integer");
        Check(values, 13, 3L, "Integer");
        Check(values, 14, "2-3", "String");
        Check(values, 15, "#VALUE!", "Error");
        Check(values, 16, "#DIV/0!", "Error");
        Check(values, 17, "#DIV/0!", "Error");
        Check(values, 18, "#NAME?", "Error");
        Check(values, 19, "#REF!", "Error");
        Check(values, 20, "#VALUE!", "Error");
        Check(values, 21, "#REF!", "Error");
        Check(values, 22, "#REF!", "Error");
        Check(values, 23, 42L, "Integer");
        Check(values, 24, 0L, "Integer");
        Check(values, 25, 23L, "Integer");
        Check(values, 26, 23L, "Integer");
        Check(values, 27, 9.5, "Double");
        Check(values, 28, "#VALUE!", "Error");
        Check(values, 29, "#REF!", "Error");
        Check(values, 30, 3L, "Integer");
        Check(values, 31, "ok", "String");
        Check(values, 32, "#REF!", "Error");
        Check(values, 33, "#REF!", "Error");
        Check(values, 34, 5L, "Integer");
        Check(values, 35, 7L, "Integer");
        Check(values, 36, 5L, "Integer");
        if (values[3].Formula != "of:=AVERAGE([.A1:.A2])") throw new InvalidOperationException("Formula text was changed.");
        if (sheet.Cells.Single(cell => cell.Column == 2 && cell.Row == 1).Value.Value.Value is not null)
            throw new InvalidOperationException("Recalculation mutated the source workbook.");

        var changed = sheet with { Cells = sheet.Cells.Select(cell => cell.Row == 1 && cell.Column == 1 ? Number(1, 1, 10) : cell).ToArray() };
        var recalculated = SpreadsheetFormulaEvaluator.Recalculate([changed, other]);
        var updated = recalculated[0].Cells.Where(cell => cell.Column == 2).ToDictionary(cell => cell.Row, cell => cell.Value);
        Check(updated, 1, 16L, "Integer");
        Check(updated, 2, 13L, "Integer");
        Check(updated, 10, 48L, "Integer");
        Check(updated, 11, 45L, "Integer");

        LiteralSheetsAndCoordinates();
        SpreadsheetAdvancedFormulaTests.Run();
    }

    private static void LiteralSheetsAndCoordinates()
    {
        // Literal sheet models are treated as immutable by the workbook connection;
        // recalculation need not allocate a second model for an unedited sheet.
        var data = new SpreadsheetSheet("Data", [Number(2, 1, 42), Text(1, 2, "label")]);
        var literalOnly = SpreadsheetFormulaEvaluator.Recalculate([data]);
        if (!ReferenceEquals(literalOnly[0], data))
            throw new InvalidOperationException("Recalculation copied a literal worksheet.");

        var formulas = new SpreadsheetSheet("Calculated", [Formula(1, 1, "Data!A2*2")]);
        var mixed = SpreadsheetFormulaEvaluator.Recalculate([data, formulas]);
        if (!ReferenceEquals(mixed[0], data) || !Equals(mixed[1].Cells[0].Value.Value.Value, 84L))
            throw new InvalidOperationException("Cross-sheet formulas did not preserve the literal worksheet.");

        ExpectInvalid(() => SpreadsheetFormulaEvaluator.Recalculate([data, data with { Name = "DATA" }]),
            "Workbook sheet names must be unique regardless of case.");
        var invalidArray = data with { ArrayFormulas = [new(new SpreadsheetRange(0, 1, 1, 1), "1")] };
        ExpectInvalid(() => SpreadsheetFormulaEvaluator.Recalculate([invalidArray, data]),
            "Invalid spreadsheet range.");

        foreach (var (column, label) in new[] { (1, "A"), (26, "Z"), (27, "AA"), (702, "ZZ"), (703, "AAA"), (16_384, "XFD") })
        {
            if (SpreadsheetCoordinates.ColumnName(column) != label ||
                SpreadsheetCoordinates.Address(1_048_576, column) != label + "1048576" ||
                SpreadsheetCoordinates.ParseAddress(label.ToLowerInvariant() + "1048576") != (1_048_576, column) ||
                SpreadsheetCoordinates.ColumnNumber(label.ToLowerInvariant()) != column)
                throw new InvalidOperationException($"Spreadsheet column {label} did not round-trip.");
        }
        ExpectInvalid(() => SpreadsheetCoordinates.ParseAddress("xfe1"), "Invalid spreadsheet column 'xfe'.");
        ExpectInvalid(() => SpreadsheetCoordinates.ParseAddress("A0"), "Invalid spreadsheet cell address 'A0'.");
        ExpectInvalid(() => SpreadsheetCoordinates.ParseAddress("A1048577"), "Invalid spreadsheet cell address 'A1048577'.");
        ExpectInvalid(() => SpreadsheetCoordinates.ParseAddress("1"), "Invalid spreadsheet column ''.");
        Parallel.For(1, SpreadsheetCoordinates.MaxColumns + 1, column =>
        {
            var name = SpreadsheetCoordinates.ColumnName(column);
            if (SpreadsheetCoordinates.ParseAddress(SpreadsheetCoordinates.Address(column, column)) != (column, column) ||
                SpreadsheetCoordinates.ColumnNumber(name) != column)
                throw new InvalidOperationException("Concurrent column name formatting did not round-trip.");
        });
        if (SpreadsheetCoordinates.ColumnName(0) != "" || SpreadsheetCoordinates.ColumnName(16_385) != "XFE" ||
            SpreadsheetCoordinates.Address(12, 16_385) != "XFE12")
            throw new InvalidOperationException("Uncached coordinate formatting changed.");
    }

    private static void ExpectInvalid(Action attempt, string expected)
    {
        try { attempt(); }
        catch (InvalidOperationException error) when (error.Message == expected) { return; }
        throw new InvalidOperationException($"Expected spreadsheet failure: {expected}");
    }

    private static SpreadsheetCell Number(int row, int column, long number) => new(row, column, new(new DatabaseValue(number), "Integer"));
    private static SpreadsheetCell Text(int row, int column, string text) => new(row, column, new(new DatabaseValue(text), "String"));
    private static SpreadsheetCell Formula(int row, int column, string formula) => new(row, column, new(new DatabaseValue(null), "Null", formula));

    private static void Check(IReadOnlyDictionary<int, SpreadsheetValue> values, int row, object expected, string kind)
    {
        if (!Equals(expected, values[row].Value.Value) || values[row].Kind != kind)
            throw new InvalidOperationException($"Formula {values[row].Formula} at B{row}: expected {expected} ({kind}), got {values[row].Value.Value} ({values[row].Kind}).");
    }
}
