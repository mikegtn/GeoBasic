using GeoBasic.Core;

internal static class DatabaseConformanceTests
{
    internal static void RegistrationAndRawSql()
    {
        foreach (var driver in new[] { "SQLite", "PostgreSQL", "MySQL", "SQLServer" })
            if (!DatabaseDrivers.Names.Contains(driver) || DatabaseDrivers.Resolve(driver.ToLowerInvariant()) != driver)
                throw new InvalidOperationException($"Database driver {driver} is missing.");
        if (DatabaseDrivers.Resolve("SQL Server") != "SQLServer" || DatabaseDrivers.Resolve("postgres") != "PostgreSQL")
            throw new InvalidOperationException("Database driver aliases are incorrect.");

        RawDatabaseSql.Validate("/* fixture */ SELECT '; COMMIT' AS text, @transaction; -- end");
        foreach (string sql in new[] { "BEGIN TRANSACTION", "SELECT 1; COMMIT", "SELECT 1 COMMIT", "SELECT 1 /*! SET autocommit=0 */", "SELECT 1 SET IMPLICIT_TRANSACTIONS ON", "SELECT 'unterminated" })
        {
            try { RawDatabaseSql.Validate(sql); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException($"Unmanaged SQL was accepted: {sql}");
        }
    }

    internal static void RunSqlite()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-db-conformance-");
        try { Run("SQLite", Path.Combine(directory.FullName, "test.sqlite"), directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }

    internal static void RunConfigured()
    {
        RunSqlite();
        DatabaseJoinTests.RunSqlite();
        DatabaseAdvancedQueryTests.RunSqlite();
        DatabaseAnalyticQueryTests.RunSqlite();
        UiDatabaseBindingTests.RunSqlite();
        UiEditableDatabaseTests.RunSqlite();
        UiDatabaseRecordTests.RunSqlite();
        SpreadsheetDatabaseTests.Run();
        SpreadsheetFormulaTests.Run();
        SpreadsheetWorkbookWriterTests.Run();
        SpreadsheetConnectionEdgeTests.Run();
        SpreadsheetWritableTests.Run();
        SpreadsheetAdvancedLanguageTests.Run();
        SpreadsheetM33ConnectionTests.Run();
        DatabaseUiEditModelTests.RunSqlite();
        DatabaseSchemaTests.RunSqlite();
        DatabaseSchemaDialectTests.Run();
        Console.WriteLine("PASS SQLite (source and bytecode, CRUD, analytical queries, database forms and record editing, schema and migrations)");
        Console.WriteLine("PASS Spreadsheet (XLSX and ODS, source and bytecode, queries, writes, creation, styles, shared and array formulas, transactions and UI binding)");
        var directory = Directory.CreateTempSubdirectory("geobasic-db-conformance-");
        try
        {
            foreach (var driver in new[] { "PostgreSQL", "MySQL", "SQLServer" })
            {
                string? source = Environment.GetEnvironmentVariable($"GEOBASIC_{driver.ToUpperInvariant()}_CONNECTION");
                if (string.IsNullOrWhiteSpace(source))
                {
                    Console.WriteLine($"SKIP {driver}: connection environment variable not set");
                    continue;
                }
                Run(driver, source, directory.FullName);
                DatabaseJoinTests.Run(driver, source);
                DatabaseAdvancedQueryTests.Run(driver, source);
                DatabaseAnalyticQueryTests.Run(driver, source);
                UiDatabaseBindingTests.Run(driver, source);
                UiEditableDatabaseTests.Run(driver, source);
                UiDatabaseRecordTests.Run(driver, source);
                DatabaseUiEditModelTests.Run(driver, source);
                DatabaseSchemaTests.Run(driver, source);
                DatabaseSchemaDialectTests.RunProvider(driver, source);
                if (driver == "PostgreSQL") PostgreSqlDatabaseTests.Run(source);
                if (driver == "MySQL") MySqlDatabaseTests.Run(source);
                if (driver == "SQLServer") SqlServerDatabaseTests.Run(source);
                Console.WriteLine($"PASS {driver} (source and bytecode, CRUD, analytical queries, database forms and record editing, schema and migrations)");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Run(string driver, string source, string directory)
    {
        string script = Path.Combine(directory, "conformance.bas");
        string compiled = Path.ChangeExtension(script, ".blc");
        File.WriteAllText(script, Program);
        BasicEngine.CompileFile(script, compiled);
        foreach (string entry in new[] { script, compiled })
        {
            string table = "gbtest_" + Guid.NewGuid().ToString("N")[..20];
            string definition = driver switch
            {
                "SQLite" => "active INTEGER, observed TEXT, elapsed TEXT, payload BLOB",
                "PostgreSQL" => "active BOOLEAN, observed TIMESTAMP WITH TIME ZONE, elapsed INTERVAL, payload BYTEA",
                "MySQL" => "active BOOLEAN, observed DATETIME(6), elapsed TIME(6), payload BLOB",
                "SQLServer" => "active BIT, observed DATETIMEOFFSET(7), elapsed NVARCHAR(64), payload VARBINARY(MAX)",
                _ => throw new InvalidOperationException("Unknown conformance driver.")
            };
            string ddl = $"CREATE TABLE {table} (id BIGINT NOT NULL PRIMARY KEY, name VARCHAR(100), platforms BIGINT, reading DOUBLE PRECISION, {definition})";
            if (driver == "MySQL") ddl += " ENGINE=InnoDB";
            try
            {
                using var input = new StringReader(string.Join("\n", driver, source, table, ddl));
                using var output = new StringWriter();
                BasicEngine.RunFile(entry, output, input);
                if (output.ToString().ReplaceLineEndings("\n") != "committed\nconformant\n")
                    throw new InvalidOperationException($"{driver} {Path.GetExtension(entry)} produced unexpected output: {output}");
            }
            finally
            {
                using var cleanup = DatabaseDrivers.Open(driver, source);
                cleanup.ExecuteSql($"DROP TABLE IF EXISTS {table}", new Dictionary<string, DatabaseValue>());
            }
        }
    }

    private const string Program = """
        Class Station
            Public Id As Integer
            Public Name As String?
            Public Platforms As Integer?
            Public Reading As Double
            Public Active As Boolean
            Public Observed As DateTime
            Public Elapsed As Duration
            Public Payload As Integer[]
        End Class
        Type Summary
            Code As Integer
            Description As String?
        End Type
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Dim driver = ReadLine()
        Dim db = New Database(driver, ReadLine())
        Dim table = ReadLine()
        Dim ddl = ReadLine()
        db.Open()
        Check(db.Driver = driver, "driver identity")
        Check(db.SupportsTransactions And db.SupportsSavepoints, "transaction capabilities")
        db.ExecuteSql(ddl)
        Check(db.Columns(table).Len() = 8, "column metadata")
        Check(db.Tables().Len() > 0, "table metadata")
        Dim query = New DBQuery(table)
        Dim station = New Station()
        station.Id = 1
        station.Name = Nothing
        station.Platforms = Nothing
        station.Reading = 1.25
        station.Active = True
        station.Observed = MakeDateTime(2026, 1, 2, 3, 4, 5)
        station.Elapsed = Seconds(90)
        station.Payload = New Integer[3]
        station.Payload[0] = 0
        station.Payload[1] = 127
        station.Payload[2] = 255
        Check(db.Insert(table, station) = 1, "insert")
        Dim result = db.SelectOne(Of Station)(query)
        Check(result.Id = 1 And result.Name = Nothing And result.Platforms = Nothing, "nullable typed row")
        Check(result.Reading = 1.25 And result.Active, "numeric and Boolean roundtrip")
        Check(result.Observed = station.Observed And result.Elapsed = station.Elapsed, "temporal roundtrip")
        Check(result.Payload[2] = 255, "binary roundtrip")
        Dim projection = New String[2]
        projection[0] = "id"
        projection[1] = "name"
        Dim map = New Dictionary(Of String,String)()
        map.Add("id", "Code")
        map.Add("name", "Description")
        Dim mapped = db.Select(Of List(Of Summary))(query.Project(projection), map)
        Check(mapped.Count = 1 And mapped[0].Code = 1 And mapped[0].Description = Nothing, "record mapping")
        Dim raw = db.Select(query)
        Check(raw[0]["name"].IsNull And raw[0]["active"].ToBool(), "raw row")
        Dim model = New List(Of Integer)()
        Transaction
            station.Id = 2
            station.Name = "Bath"
            db.Insert(table, station)
            model.Add(2)
            Try
                Transaction
                    station.Id = 3
                    db.Insert(table, station)
                    model.Add(3)
                    Print "discard nested"
                    Throw "rollback nested"
                End Transaction
            Catch error
                Check(station.Id = 2 And model.Count = 1, "nested memory rollback")
            End Try
            Check(db.Count(query) = 2, "native savepoint rollback")
            Print "committed"
        End Transaction
        Try
            Transaction
                Transaction
                    station.Id = 3
                    db.Insert(table, station)
                    model.Add(3)
                End Transaction
                Print "discard outer"
                Throw "rollback outer"
            End Transaction
        Catch error
            Check(station.Id = 2 And model.Count = 1, "outer memory rollback")
        End Try
        Check(db.Count(query) = 2, "outer native rollback")
        Dim first = New Dictionary(Of String,DBValue)()
        Dim second = New Dictionary(Of String,DBValue)()
        first.Add("id", New DBValue(3))
        second.Add("id", New DBValue(3))
        Dim batch = New List(Of Dictionary(Of String,DBValue))()
        batch.Add(first)
        batch.Add(second)
        Transaction
            Dim caught = False
            Try
                db.InsertMany(table, batch)
            Catch error
                caught = True
            End Try
            Check(caught And db.Count(query) = 2, "caught bulk rollback")
            second["id"] = New DBValue(4)
            second.Add("name", New DBValue("Batch station"))
            Check(db.InsertMany(table, batch) = 2, "successful bulk")
            Check(db.SelectOne(Of String)(query.Where("id", "=", New DBValue(4)).Project(Split("name", ","))) = "Batch station", "bulk row shape")
        End Transaction
        Dim idColumn = New String[1]
        idColumn[0] = "id"
        Dim returned = New Dictionary(Of String,DBValue)()
        returned.Add("id", New DBValue(5))
        If db.SupportsReturning Then
            Check(db.InsertReturning(Of Integer)(table, returned, idColumn) = 5, "insert returning")
        Else
            Check(db.Insert(table, returned) = 1, "insert without returning")
        End If
        Dim ids = db.Select(Of Integer[])(query.Project(idColumn).OrderBy("id", True).Limit(2, 1))
        Check(ids.Len() = 2 And ids[0] = 4 And ids[1] = 3, "pagination")
        Check(db.Count(query.Limit(2, 1)) = 2 And Not db.Exists(query.Limit(0)), "bounded count and existence")
        Dim filter = query.Where("id", "=", New DBValue(1))
        Dim changes = New Dictionary(Of String,DBValue)()
        changes.Add("name", New DBValue("Bristol"))
        Check(db.Update(filter, changes) = 1, "update")
        Check(db.SelectOne(Of Station)(filter).Name = "Bristol", "updated value")
        Dim args = New Dictionary(Of String,DBValue)()
        args.Add("id", New DBValue(1))
        Dim fromSql = db.QuerySql(Of Integer[])("SELECT id FROM " & table & " WHERE id = @id", args)
        Check(fromSql.Len() = 1 And fromSql[0] = 1, "raw parameter")
        Dim rejected = False
        Try
            db.Delete(query)
        Catch error
            rejected = True
        End Try
        Check(rejected And db.Count(query) = 5, "unfiltered delete guard")
        rejected = False
        Try
            db.Delete(query.Where("typo", "=", New DBValue("typo")))
        Catch error
            rejected = True
        End Try
        Check(rejected And db.Count(query) = 5, "missing column guard")
        Check(db.Delete(query.Where("id", ">", New DBValue(2))) = 3, "filtered delete")
        Check(db.Count(query) = 2, "final rows")
        db.Close()
        Print "conformant"
        """;
}
