using GeoBasic.Core;

internal static class DatabaseSchemaTests
{
    private const string HistoryTable = "__geobasic_migrations";

    internal static void RunSqlite()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-schema-");
        try { Run("SQLite", Path.Combine(directory.FullName, "schema.sqlite")); }
        finally { directory.Delete(recursive: true); }
    }

    internal static void Run(string driver, string source)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-schema-program-");
        try
        {
            string script = Path.Combine(directory.FullName, "schema.bas");
            string compiled = Path.ChangeExtension(script, ".blc");
            File.WriteAllText(script, SchemaProgram);
            BasicEngine.CompileFile(script, compiled);
            foreach (var entry in new[] { script, compiled })
            {
                string prefix = "gb_schema_" + Guid.NewGuid().ToString("N")[..12];
                string parent = prefix + "_parent", child = prefix + "_child", renamed = prefix + "_renamed";
                string scratch = prefix + "_scratch", renamedScratch = prefix + "_scratch2", broken = prefix + "_broken";
                RequireUnusedHistory(driver, source);
                try
                {
                    using var input = new StringReader(string.Join("\n", driver, source, parent, child, renamed, scratch, renamedScratch, broken));
                    using var output = new StringWriter();
                    BasicEngine.RunFile(entry, output, input);
                    if (output.ToString().ReplaceLineEndings("\n") != "schema conformant\n")
                        throw new InvalidOperationException($"{driver} schema {Path.GetExtension(entry)} produced unexpected output: {output}");
                }
                finally
                {
                    Cleanup(driver, source, renamedScratch, scratch, broken, renamed, child, parent, HistoryTable);
                }
            }
            ConcurrentMigration(driver, source, directory.FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void RequireUnusedHistory(string driver, string source)
    {
        using var connection = DatabaseDrivers.Open(driver, source);
        if (((IDatabaseSchemaConnection)connection).TableExists(HistoryTable))
            throw new InvalidOperationException("Schema conformance requires a disposable database without GeoBasic migration history.");
    }

    private static void Cleanup(string driver, string source, params string[] tables)
    {
        using var connection = DatabaseDrivers.Open(driver, source);
        foreach (string table in tables)
            connection.ExecuteSql($"DROP TABLE IF EXISTS {table}", new Dictionary<string, DatabaseValue>());
    }

    private static void ConcurrentMigration(string driver, string source, string directory)
    {
        RequireUnusedHistory(driver, source);
        string table = "gb_concurrent_" + Guid.NewGuid().ToString("N")[..12];
        string script = Path.Combine(directory, "concurrent.bas");
        File.WriteAllText(script, """
            Dim db = New Database(ReadLine(), ReadLine())
            Dim table = New DBTable(ReadLine()).Column("id", "Integer").PrimaryKey("id")
            db.Open()
            Print db.Migrate(New DBMigration(1, "concurrent").CreateTable(table))
            db.Close()
            """);
        try
        {
            var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                using var input = new StringReader(string.Join("\n", driver, source, table));
                using var output = new StringWriter();
                BasicEngine.RunFile(script, output, input);
                return output.ToString().Trim();
            })).ToArray();
            Task.WhenAll(tasks).GetAwaiter().GetResult();
            if (!tasks.Select(task => task.Result).Order().SequenceEqual(new[] { "False", "True" }))
                throw new InvalidOperationException($"{driver} concurrent migration did not execute exactly once.");
        }
        finally { Cleanup(driver, source, table, HistoryTable); }
    }

    private const string SchemaProgram = """
        Type JoinedStation
            ParentName As String
            ChildName As String?
        End Type
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Dim driver = ReadLine()
        Dim db = New Database(driver, ReadLine())
        Dim parent = ReadLine()
        Dim child = ReadLine()
        Dim renamed = ReadLine()
        Dim scratch = ReadLine()
        Dim renamedScratch = ReadLine()
        Dim broken = ReadLine()
        db.Open()
        Check(db.SupportsJoinedQueries, "joined query capability")
        Check(db.SchemaVersion() = 0, "empty schema version")
        Dim parentTable = New DBTable(parent).Column("id", "Integer").Column("name", "String").PrimaryKey("id")
        Dim childTable = New DBTable(child).Column("id", "Integer").Column("parent_id", "Integer").Column("name", "String").PrimaryKey("id").ForeignKey("parent_id", parent, "id", "Cascade")
        Dim indexColumns = New String[1]
        indexColumns[0] = "parent_id"
        Dim migration = New DBMigration(1, "initial").CreateTable(parentTable).CreateTable(childTable).CreateIndex(child, child & "_ix", indexColumns)
        Check(migration.StepCount = 3, "immutable migration steps")
        Check(db.Migrate(migration), "initial migration")
        Check(Not db.Migrate(migration) And db.SchemaVersion() = 1, "idempotent versioned migration")
        Dim changed = False
        Try
            db.Migrate(New DBMigration(1, "initial").CreateTable(parentTable))
        Catch error
            changed = True
        End Try
        Check(changed, "changed migration fingerprint rejected")
        Check(db.TableExists(parent) And db.TableExists(child), "schema metadata")
        Dim row = New Dictionary(Of String,DBValue)()
        row.Add("id", New DBValue(1))
        row.Add("name", New DBValue("Bristol"))
        db.Insert(parent, row)
        row["id"] = New DBValue(2)
        row["name"] = New DBValue("Bath")
        db.Insert(parent, row)
        Dim link = New Dictionary(Of String,DBValue)()
        link.Add("id", New DBValue(10))
        link.Add("parent_id", New DBValue(99))
        link.Add("name", New DBValue("Invalid"))
        Dim rejected = False
        Try
            db.Insert(child, link)
        Catch error
            rejected = True
        End Try
        Check(rejected And db.Count(New DBQuery(child)) = 0, "foreign key integrity")
        link["parent_id"] = New DBValue(1)
        link["name"] = New DBValue("Temple Meads")
        db.Insert(child, link)
        Dim stepTwo = New DBMigration(2, "add and rename").AddColumn(child, New DBColumn("active", "Boolean").WithDefault(New DBValue(True))).RenameColumn(child, "name", "label").RenameTable(child, renamed)
        Check(db.Migrate(stepTwo) And db.SchemaVersion() = 2, "schema evolution")
        Check(Not db.TableExists(child) And db.TableExists(renamed), "rename table")
        Dim childRows = db.Select(New DBQuery(renamed))
        Check(childRows[0]["active"].ToBool() And childRows[0]["label"].ToStr() = "Temple Meads", "default and rename preserved existing row")
        Dim joinQuery = New DBQuery(parent).Alias("p").LeftJoin(renamed, "c", "p.id", "c.parent_id").ProjectAs("p.name", "ParentName").ProjectAs("c.label", "ChildName").OrderBy("p.id")
        Dim joined = db.Select(Of JoinedStation[])(joinQuery)
        Check(joined.Len() = 2 And joined[0].ChildName = "Temple Meads" And joined[1].ChildName = Nothing, "typed left join")
        Check(joined[0].ParentName = "Bristol" And db.Count(joinQuery) = 2, "joined row count")
        Try
            Transaction
                db.Delete(New DBQuery(parent).Where("id", "=", New DBValue(1)))
                Check(db.Count(New DBQuery(renamed)) = 0, "foreign key cascade")
                Throw "rollback cascade"
            End Transaction
        Catch error
            Check(error.Message = "rollback cascade", "cascade check reached")
            Check(db.Count(New DBQuery(renamed)) = 1, "native relationship rollback")
        End Try
        Dim scratchTable = New DBTable(scratch).Column(New DBColumn("id", "Integer").Identity()).Column("name", "String", True).PrimaryKey("id")
        db.CreateTable(scratchTable)
        Dim values = New Dictionary(Of String,DBValue)()
        values.Add("name", New DBValue("Generated"))
        db.Insert(scratch, values)
        Dim ids = New String[1]
        ids[0] = "id"
        Check(db.SelectOne(Of Integer)(New DBQuery(scratch).Project(ids)) > 0, "generated identity")
        db.AddColumn(scratch, New DBColumn("extra", "String", True))
        db.RenameColumn(scratch, "extra", "ignored")
        db.DropColumn(scratch, "ignored")
        db.RenameTable(scratch, renamedScratch)
        Check(db.TableExists(renamedScratch) And Not db.TableExists(scratch), "direct schema operations")
        db.DropTable(renamedScratch)
        Check(Not db.TableExists(renamedScratch), "direct drop")
        Dim thirdTable = New DBTable(broken).Column("id", "Integer").PrimaryKey("id")
        rejected = False
        Try
            Transaction
                db.CreateTable(thirdTable)
            End Transaction
        Catch error
            rejected = True
        End Try
        Check(rejected And Not db.TableExists(broken), "schema effects prohibited in language Transaction")
        Dim failed = New DBMigration(3, "failure").CreateTable(thirdTable).CreateTable(parentTable)
        rejected = False
        Try
            db.Migrate(failed)
        Catch error
            rejected = True
        End Try
        Check(rejected, "failed migration")
        If db.SupportsTransactionalDdl Then
            Check(Not db.TableExists(broken) And db.SchemaVersion() = 2, "transactional DDL and history rollback")
            Check(db.Migrate(New DBMigration(3, "revised").CreateTable(thirdTable)), "retry after atomic rollback")
            Check(db.SchemaVersion() = 3 And db.TableExists(broken), "revised migration applied")
        Else
            Check(db.TableExists(broken), "nontransactional DDL is durable")
            rejected = False
            Try
                db.Migrate(failed)
            Catch error
                rejected = InStr(error.Message, "incomplete") > 0
            End Try
            Check(rejected, "incomplete migration blocks unsafe replay")
            Dim journal = db.SelectOne(Of Dictionary(Of String,DBValue))(New DBQuery("__geobasic_migrations").Where("version", "=", New DBValue(3)))
            Check(journal["status"].ToStr() = "pending" And journal["completed"].ToInt() = 1, "nontransactional progress journal")
        End If
        db.Close()
        Print "schema conformant"
        """;
}
