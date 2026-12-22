using GeoBasic.Core;

internal static class DatabaseExpressionLanguageTests
{
    public static void Run()
    {
        const string module = """
            Module Expressions
                Function PassThrough(Of T As Class)(value As T) As T
                    Return value
                End Function
                Function Eligible() As DBExpr
                    Dim range = New DBExpr("s.platforms").Between(New DBValue(2), New DBExpr(New DBValue(10)))
                    Return PassThrough(range.And(New DBExpr("s.label").IsNull().Not()))
                End Function
                Function Summaries(filter As DBExpr) As DBQuery
                    Dim total = New DBExpr("*").Aggregate("COUNT")
                    Return New DBQuery("stations").Alias("s").Where(filter).GroupBy("s.region_id").ProjectAs("s.region_id", "RegionId").ProjectAs(total, "Total").Aggregate("SUM", "s.platforms", "Platforms").Having(total.Compare(">=", New DBValue(1))).OrderBy(total, True).OrderBy("s.region_id")
                End Function
                Function PopulatedRegions() As DBQuery
                    Dim nested = New DBQuery("stations").Alias("s").Where(New DBExpr("s.region_id").Compare("=", New DBExpr("r.id").Outer()))
                    Return New DBQuery("regions").Alias("r").Where(New DBExpr(nested).Exists()).ProjectAs("r.name", "Name").OrderBy("r.id")
                End Function
            End Module
            """;
        const string source = """
            Import Expressions
            Type RegionSummary
                RegionId As Integer
                Total As Integer
                Platforms As Integer?
            End Type
            Dim db = New Database("SQLite", "Data Source=:memory:")
            db.Open()
            Try
                Print db.SupportsAdvancedQueries
                db.ExecuteSql("CREATE TABLE regions (id INTEGER PRIMARY KEY, name TEXT NOT NULL)")
                db.ExecuteSql("CREATE TABLE stations (id INTEGER PRIMARY KEY, region_id INTEGER NOT NULL, platforms INTEGER, label TEXT)")
                db.ExecuteSql("INSERT INTO regions VALUES (1,'West'),(2,'North'),(3,'Empty')")
                db.ExecuteSql("INSERT INTO stations VALUES (1,1,4,'Bath'),(2,1,10,'Bristol'),(3,2,2,'York'),(4,2,NULL,NULL)")
                Dim eligible = Expressions.Eligible()
                Print eligible.Kind
                Dim query = Expressions.Summaries(eligible)
                Print db.Count(query)
                Dim results = db.Select(Of RegionSummary[])(query)
                Print results[0].RegionId
                Print results[0].Total
                Print results[0].Platforms
                Print results[1].RegionId
                Print results[1].Total
                Print results[1].Platforms
                Dim populated = db.Select(Of String[])(Expressions.PopulatedRegions())
                Print populated[0]
                Print populated[1]
                Dim values = New DBValue[2]
                values[0] = New DBValue("Bath")
                values[1] = New DBValue("York")
                Dim names = New DBExpr("label")
                Dim member = names.In(values)
                Print db.Count(New DBQuery("stations").Where(member))
                Print db.Count(New DBQuery("stations").Where(names.NotIn(values)))
                Dim north = New DBQuery("regions").Where("name", "=", New DBValue("North")).ProjectAs("id", "Id")
                Print db.Count(New DBQuery("stations").Where(New DBExpr("region_id").In(north)))
                Dim maximum = New DBQuery("stations").Aggregate("MAX", "platforms", "Max")
                Dim scalar = New DBQuery("stations").Where("id", "=", New DBValue(1)).ProjectAs(New DBExpr(maximum), "Max")
                Print db.SelectOne(Of Integer?)(scalar)
                Print db.Count(New DBQuery("stations").Where(names.Compare("=", New DBValue(Nothing))))
                Dim filter = New DBExpr("id").Compare("=", New DBValue(1))
                Try
                    Transaction
                        Dim changes = New Dictionary(Of String,DBValue)()
                        changes.Add("platforms", New DBValue(5))
                        Print db.Update(New DBQuery("stations").Where(filter), changes)
                        filter = filter.Or(New DBExpr("id").Compare("=", New DBValue(2)))
                        Throw "undo filter and update"
                    End Transaction
                Catch err
                    Print err.Message
                End Try
                Print filter.Kind
                Print db.Count(New DBQuery("stations").Where(filter))
                Dim restored = New DBQuery("stations").Where(filter).ProjectAs("platforms", "Value")
                Print db.SelectOne(Of Integer)(restored)
                Print db.Delete(New DBQuery("stations").Where(names.IsNull()))
                Print db.Count(New DBQuery("stations"))
            Finally
                db.Close()
            End Try
            """;
        const string expected = "True\nLogical\n2\n1\n2\n14\n2\n1\n2\nWest\nNorth\n2\n1\n2\n10\n1\nundo filter and update\nComparison\n1\n4\n1\n3\n";

        var directory = Directory.CreateTempSubdirectory("geobasic-db-expressions-language-");
        try
        {
            string library = Path.Combine(directory.FullName, "Expressions.bas");
            string compiledLibrary = Path.ChangeExtension(library, ".blc");
            string entry = Path.Combine(directory.FullName, "main.bas");
            string compiledEntry = Path.ChangeExtension(entry, ".blc");
            File.WriteAllText(library, module);
            File.WriteAllText(entry, source);
            Verify(entry, expected);
            BasicEngine.CompileFile(library, compiledLibrary);
            File.Delete(library);
            Verify(entry, expected);
            BasicEngine.CompileFile(entry, compiledEntry);
            File.Delete(compiledLibrary);
            Verify(compiledEntry, expected);
            var observer = new ExpressionObserver();
            BasicEngine.PrepareDebugFile(compiledEntry).Run(TextWriter.Null, null, observer);
            if (!observer.Inspected)
                throw new InvalidOperationException("The debugger did not inspect the compiled database expression.");
        }
        finally { directory.Delete(recursive: true); }

        ExpectCheckError("Dim e = New DBExpr(1)", "requires one");
        ExpectCheckError("Dim e = New DBExpr(\"name\")\ne.Kind = \"Literal\"", "read-only");
        ExpectCheckError("Dim e = New DBExpr(\"name\")\nDim x = e.Compare(\"=\", 1)", "expects DBExpr");
        ExpectCheckError("Dim e = New DBExpr(\"name\")\nDim x = e.And(New DBValue(True))", "expects DBExpr");
        ExpectCheckError("Dim e = New DBExpr(\"name\")\nDim x = e.In(New Integer[2])", "expects DBValue[]");
        ExpectCheckError("Dim q = New DBQuery(\"stations\")\nDim x = q.Where(\"name\")", "expects DBExpr");
        ExpectCheckError("Dim And = True", "identifier");
    }

    private static void Verify(string path, string expected)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        string actual = output.ToString().ReplaceLineEndings("\n");
        if (actual != expected)
            throw new InvalidOperationException($"Unexpected database expression language result:\n{actual}\nExpected:\n{expected}");
    }

    private static void ExpectCheckError(string source, string diagnostic)
    {
        try
        {
            BasicEngine.Check(source);
            throw new InvalidOperationException($"Expected a type error for: {source}");
        }
        catch (BasicException error) when (error.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase)) { }
    }

    private sealed class ExpressionObserver : IBasicDebugger
    {
        public bool Inspected { get; private set; }

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            if (Inspected) return;
            var expression = getFrames()[0].Variables.SingleOrDefault(variable => variable.Name == "eligible");
            if (expression is null) return;
            var fields = expression.ReadChildren!(0, expression.ChildCount);
            if (expression.Type != "DBExpr" || fields.Single(field => field.Name == "Kind").Value != "Logical")
                throw new InvalidOperationException("Incorrect database expression debugger metadata.");
            Inspected = true;
        }
    }
}
