using GeoBasic.Core;

internal static class SpreadsheetAdvancedLanguageTests
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-create-workbook-");
        try
        {
            string script = Path.Combine(directory.FullName, "create.bas");
            string compiled = Path.ChangeExtension(script, ".blc");
            File.WriteAllText(script, Program);
            BasicEngine.CompileFile(script, compiled);
            foreach (string extension in new[] { ".xlsx", ".ods" })
            foreach (string entry in new[] { script, compiled })
            {
                string workbook = Path.Combine(directory.FullName, Path.GetExtension(entry)[1..] + extension);
                using var input = new StringReader(workbook);
                using var output = new StringWriter();
                BasicEngine.RunFile(entry, output, input);
                if (output.ToString().Trim() != "advanced workbook conformant")
                    throw new InvalidOperationException(output.ToString());
                var sheets = SpreadsheetWorkbookReader.Read(workbook);
                var stations = sheets.Single(sheet => sheet.Name == "Stations");
                if (sheets.Count != 3 || stations.ArrayFormulas.Single().Range.Address != "D2:D4" ||
                    stations.Cells.Single(cell => cell.Row == 3 && cell.Column == 3).Value.Formula?.Contains("B3") != true)
                    throw new InvalidOperationException("Worksheet or formula metadata was not persisted.");
                using var reopened = DatabaseDrivers.Open("Spreadsheet", workbook);
                var last = reopened.Select(new DatabaseQuery("Stations").Where("_Row", "=", new DatabaseValue(4L))
                    .Project(["Shared", "ArrayTotal"])).Single();
                if (!Equals(last.Values[0].Value, 8L) || !Equals(last.Values[1].Value, 40L) ||
                    reopened.Count(new DatabaseQuery("Blank_sheet")) != 0)
                    throw new InvalidOperationException("Formula caches or styled blank cells did not survive reopening.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private const string Program = """
        Sub Check(test As Boolean, message As String)
            If Not test Then
                Throw message
            End If
        End Sub
        Dim db = New Database("Spreadsheet", ReadLine())
        db.Open()
        Check(db.TableExists("Sheet1"), "created initial sheet")
        Try
            Transaction
                db.CreateWorksheet("Temporary")
                Throw "rollback sheet"
            End Transaction
        Catch error
            Check(Not db.TableExists("Temporary"), "rolled back worksheet")
        End Try
        Transaction
            db.CreateWorksheet("Stations", Split("Station,Platforms,Shared,ArrayTotal", ","))
            db.CreateWorksheet("Blank sheet")
            Dim rows = New List(Of Dictionary(Of String,DBValue))()
            For index As Integer = 2 To 4
                Dim row = New Dictionary(Of String,DBValue)()
                row.Add("_Row", New DBValue(index))
                row.Add("Station", New DBValue("Station" & ToStr(index)))
                row.Add("Platforms", New DBValue(index))
                rows.Add(row)
            Next index
            Check(db.InsertMany("Stations", rows) = 3, "bulk insertion")
            db.SetSharedFormula("Stations", "C2:C4", "=B2*2")
            db.SetArrayFormula("Stations", "D2:D4", "=B2:B4*10")
            Dim style = New Dictionary(Of String,String)()
            style.Add("Bold", "True")
            style.Add("Italic", "True")
            style.Add("FontColor", "#123456")
            style.Add("FillColor", "#E8EEF4")
            style.Add("HorizontalAlignment", "Center")
            db.FormatRange("Stations", "A1:D1", style)
            Dim numberStyle = New Dictionary(Of String,String)()
            numberStyle.Add("NumberFormat", "Integer")
            db.FormatRange("Stations", "B2:D4", numberStyle)
            db.FormatRange("Blank sheet", "A1:B2", style)
            Check(db.Count(New DBQuery("Stations")) = 3, "transaction sees inserted rows")
        End Transaction
        Dim cells = New DBQuery("Stations_Cells")
        Dim c2 = cells.Where("Address", "=", New DBValue("C2"))
        Dim d2 = cells.Where("Address", "=", New DBValue("D2"))
        Dim d3 = cells.Where("Address", "=", New DBValue("D3"))
        Check(db.SelectOne(Of Integer)(c2.Project(Split("Value", ","))) = 4, "shared formula")
        Check(db.SelectOne(Of Integer)(d2.Project(Split("Value", ","))) = 20, "array formula")
        Dim changes = New Dictionary(Of String,DBValue)()
        changes.Add("Platforms", New DBValue(5))
        db.Update(New DBQuery("Stations").Where("_Row", "=", New DBValue(2)), changes)
        Check(db.SelectOne(Of Integer)(d2.Project(Split("Value", ","))) = 50, "array dependency")
        Dim rejected = False
        Try
            db.Delete(d3)
        Catch error
            rejected = True
        End Try
        Check(rejected, "array member protected")
        Try
            Transaction
                db.ClearArrayFormula("Stations", "D2:D4")
                Throw "rollback array"
            End Transaction
        Catch error
            Check(db.SelectOne(Of Integer)(d2.Project(Split("Value", ","))) = 50, "array restored")
        End Try
        db.Close()
        Print "advanced workbook conformant"
        """;
}
