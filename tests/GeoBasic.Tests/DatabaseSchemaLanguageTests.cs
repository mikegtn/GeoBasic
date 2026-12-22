using GeoBasic.Core;

internal static class DatabaseSchemaLanguageTests
{
    public static void Run()
    {
        const string module = """
            Module Schemas
                Function PassThrough(Of T As Class)(value As T) As T
                    Return value
                End Function
                Function Plan() As DBMigration
                    Dim id = New DBColumn("id", "Integer").Identity()
                    Dim districts = New DBTable("districts").Column(id).Column("name", "String", False, 64).PrimaryKey("id")
                    Dim stations = New DBTable("stations").Column("id", "Integer").Column("district", "Integer").Column("name", "String", True, 64).PrimaryKey("id").ForeignKey("district", "districts", "id")
                    Return New DBMigration(1, "Rail network").CreateTable(districts).CreateTable(stations)
                End Function
                Function StationNames() As DBQuery
                    Return New DBQuery("districts").Alias("d").LeftJoin("stations", "s", "d.id", "s.district").ProjectAs("s.name", "StationName")
                End Function
            End Module
            """;
        const string source = """
            Import Schemas
            Dim definition = New DBColumn("label", "String", True, 42)
            Dim defaulted = Schemas.PassThrough(definition.WithDefault(New DBValue("Unknown")))
            Print definition.Name
            Print definition.Type
            Print definition.Nullable
            Print definition.Length
            Print definition.HasDefault
            Print defaulted.HasDefault
            Dim table = New DBTable("labels").Column(definition)
            Dim columns = table.Columns
            columns[0] = New DBColumn("other", "Integer")
            Print table.Columns[0].Name
            Try
                Transaction
                    table = table.Column("another", "Integer")
                    Throw "rollback definition"
                End Transaction
            Catch err
                Print err.Message
            End Try
            Print table.Columns.Len()
            Dim plan = Schemas.Plan()
            Print plan.Version
            Print plan.Name
            Print plan.StepCount
            Dim db = New Database("SQLite", "Data Source=:memory:")
            db.Open()
            Try
                Print db.SupportsTransactionalDdl
                Print db.SchemaVersion()
                Print db.Migrate(plan)
                Print db.Migrate(plan)
                Print db.SchemaVersion()
                Print db.TableExists("stations")
                Dim district = New Dictionary(Of String,DBValue)()
                district.Add("id", New DBValue(1))
                district.Add("name", New DBValue("West"))
                Print db.Insert("districts", district)
                Dim names = db.Select(Of String?[])(Schemas.StationNames())
                Print names.Len()
                Print names[0] = Nothing
                Try
                    Transaction
                        db.DropTable("stations")
                    End Transaction
                Catch err
                    Print "schema guarded"
                End Try
                Print db.TableExists("stations")
            Finally
                db.Close()
            End Try
            """;
        const string expected = "label\nString\nTrue\n42\nFalse\nTrue\nlabel\nrollback definition\n1\n1\nRail network\n2\nTrue\n0\nTrue\nFalse\n1\nTrue\n1\n1\nTrue\nschema guarded\nTrue\n";

        var directory = Directory.CreateTempSubdirectory("geobasic-db-schema-language-");
        try
        {
            string library = Path.Combine(directory.FullName, "Schemas.bas");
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
            var observer = new SchemaObserver();
            BasicEngine.PrepareDebugFile(compiledEntry).Run(TextWriter.Null, null, observer);
            if (!observer.Inspected)
                throw new InvalidOperationException("The debugger did not inspect the compiled migration definition.");
        }
        finally { directory.Delete(recursive: true); }

        ExpectCheckError("Dim c = New DBColumn(1, \"String\")", "expects String");
        ExpectCheckError("Dim c = New DBColumn(\"title\", \"String\")\nc.Type = \"Integer\"", "read-only");
        ExpectCheckError("Dim t = New DBTable(\"stations\")\nt.PrimaryKey(1)", "expects String[]");
        ExpectCheckError("Dim m = New DBMigration(1, \"setup\")\nm.AddColumn(\"stations\", \"name\")", "expects DBColumn");
        ExpectCheckError("Dim q = New DBQuery(\"stations\")\nDim r = q.InnerJoin(\"regions\", \"r\", \"s.region\")", "expects 4 arguments");
    }

    private static void Verify(string path, string expected)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        string actual = output.ToString().ReplaceLineEndings("\n");
        if (actual != expected)
            throw new InvalidOperationException($"Unexpected native schema language result:\n{actual}\nExpected:\n{expected}");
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

    private sealed class SchemaObserver : IBasicDebugger
    {
        public bool Inspected { get; private set; }

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            if (Inspected) return;
            var locals = getFrames()[0].Variables;
            var plan = locals.SingleOrDefault(variable => variable.Name == "plan");
            if (plan is null) return;
            var fields = plan.ReadChildren!(0, plan.ChildCount);
            if (plan.Type != "DBMigration" || fields.Single(field => field.Name == "Version").Value != "1" ||
                fields.Single(field => field.Name == "StepCount").Value != "2")
                throw new InvalidOperationException("Incorrect migration debugger metadata.");
            Inspected = true;
        }
    }
}
