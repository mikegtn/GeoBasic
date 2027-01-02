using GeoBasic.Core;
using System.Globalization;
using System.Text;

internal static class DataFoundationTests
{
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    internal static void Run(string fixtures)
    {
        string path = Path.Combine(fixtures, "tokens-1900.xlsx");
        foreach (bool date1904 in new[] { false, true })
        {
            var sheet = DataWorksheet.Read(Path.Combine(fixtures, date1904 ? "tokens-1904.xlsx" : "tokens-1900.xlsx"), "Tokens", 2);
            var expected = File.ReadAllLines(Path.Combine(fixtures, "expected-cells.csv")).Skip(1).ToArray();
            Require(sheet.Rows.Count == expected.Length && sheet.Rows[0][0].Raw == "001", "Shape or leading zeros");
            for (int i = 0; i < expected.Length; i++)
            {
                var cell = sheet.Rows[i][1];
                decimal? number = cell.ReadDecimal(out var reason);
                var actual = string.Join(",", cell.Cell, cell.Kind, cell.Raw, number?.ToString(CultureInfo.InvariantCulture), reason);
                Require(actual == expected[i], $"Cell mismatch {actual}, expected {expected[i]}");
                Require(cell.Date1904 == date1904 && cell.Record == i + 1 && cell.FirstLine == i + 3, "Coordinates");
            }
            Require(sheet.Rows[0][1].ReadDecimal(out _) * 100m == 9007199254740993m, "Rounded through Double");
            Require(sheet.Rows[7][1].SerialDate() == new DateTimeOffset(date1904 ? 1904 : 1900, 3,
                date1904 ? 2 : 1, 0, 0, 0, TimeSpan.Zero), "Date system");
            Require((sheet.Rows[8][1].SerialDate() == null) == !date1904, "1900 leap day");
        }
        Reject<InvalidDataException>(() => DataWorksheet.Read(path, "tokens", 2));
        Reject<InvalidDataException>(() => DataWorksheet.Read(path, "Tokens", 99));
        var small = DataWorksheet.Read(path, "Small", 1);
        using var csv = new DataCsvReader(Path.Combine(fixtures, "small.csv"), 3);
        var rows = csv.ReadBatch()!;
        foreach (var source in new[] { rows.ToArray(), small.Rows.ToArray() })
        {
            Require(source.Length == 3 && source[0][1].ReadDecimal(out _) + source[1][1].ReadDecimal(out _) == 0.30m,
                "Small amounts");
            var bad = source[2][1];
            Require(bad.Column == "Amount" && bad.Record == 3 && bad.Raw == "TBC" && bad.FirstLine == 4 &&
                bad.ReadDecimal(out var why) == null && why == "invalid_decimal", "Rejection");
        }
        using var mixed = new DataCsvReader(Path.Combine(fixtures, "mixed.csv"), 1);
        decimal sum = 0m;
        var reasons = new List<string>();
        while (mixed.ReadBatch() is { } batch)
        {
            var cell = batch.Single()[1];
            var value = cell.ReadDecimal(out var reason);
            if (reason != null) reasons.Add(reason);
            else sum += value!.Value;
            if (cell.Record == 2) Require(cell.FirstLine == 3 && cell.LastLine == 4, "Multiline field");
            if (cell.Record == 3) Require(cell.FirstLine == 5 && batch[0][2].Raw == "say \"yes\"", "Quote");
        }
        Require(sum == -2.495m && reasons.SequenceEqual(["empty", "invalid_decimal"]), "Mixed CSV diagnostics");
        mixed.Dispose();
        Reject<ObjectDisposedException>(() => mixed.ReadBatch());
        using var broken = new DataCsvReader(Path.Combine(fixtures, "broken.csv"), 1);
        Require(broken.ReadBatch()!.Count == 1, "First CSV batch");
        Reject<InvalidDataException>(() => broken.ReadBatch());
        var dir = Directory.CreateTempSubdirectory("geobasic-m1-");
        try
        {
            string file = Path.Combine(dir.FullName, "input.csv");
            File.WriteAllText(file, "Key,Amount\r\n001,0.10\r\n", new UTF8Encoding(true));
            using (var bom = new DataCsvReader(file, 1))
                Require(bom.Headers[0] == "Key" && bom.ReadBatch()![0][0].Raw == "001", "UTF-8 BOM");
            foreach (var invalid in new[] { "a,a\n", "a,b\n1\n", "a\n\"bad\"x\n", "a\nab\"c\n" })
            {
                File.WriteAllText(file, invalid);
                Reject<InvalidDataException>(() => { using var input = new DataCsvReader(file, 1); input.ReadBatch(); });
            }
            File.WriteAllBytes(file, [65, 10, 255]);
            Reject<DecoderFallbackException>(() => { using var input = new DataCsvReader(file, 1); input.ReadBatch(); });

            string program = Path.Combine(dir.FullName, "cost.bas");
            File.WriteAllText(program, "Print 12.30D\n");
            var artifact = BytecodeFile.Read(BasicEngine.ReadProgramImage(program), program);
            foreach (var literal in new[] { "012.30", "12.31", "1E2", "+12.30", "-0.00", "1.00000000000000000000000000000" })
            {
                var code = new BytecodeProgram(artifact.Code.Bodies.Select(body => new BytecodeBody(body.Key,
                    body.Instructions.Select(ins => ins.Code == OpCode.PushDecimal ? ins with { Text = literal } : ins).ToArray())));
                var image = BytecodeFile.Encode(artifact with { Code = code });
                Reject<BasicException>(() => BasicEngine.CheckCompiledProgram(image, program));
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
