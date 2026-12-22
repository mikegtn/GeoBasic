using GeoBasic.Core;

internal static class DatabaseJoinTests
{
    internal static void RunSqlite()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-joins-");
        try
        {
            string source = Path.Combine(directory.FullName, "joins.sqlite");
            Run("SQLite", source);
            using var connection = DatabaseDrivers.Open("SQLite", source);
            connection.ExecuteSql("CREATE TABLE literal_names (\"a.b\" INTEGER)", NoParameters);
            connection.Insert("literal_names", new Dictionary<string, DatabaseValue> { ["a.b"] = new(17L) });
            var literal = new DatabaseQuery("literal_names").Where("a.b", "=", new DatabaseValue(17L)).Project(["a.b"]);
            var row = connection.Select(literal).Single();
            Equal("a.b", row.Columns.Single());
            Equal(17L, row.Values.Single().Value);
        }
        finally { directory.Delete(recursive: true); }
    }

    internal static void Run(string driver, string source)
    {
        string prefix = "gbjoin_" + Guid.NewGuid().ToString("N")[..12];
        string areas = prefix + "_areas";
        string stations = prefix + "_stations";
        var directory = Directory.CreateTempSubdirectory("geobasic-join-program-");

        using var connection = DatabaseDrivers.Open(driver, source);
        try
        {
            string engine = driver == "MySQL" ? " ENGINE=InnoDB" : "";
            connection.ExecuteSql($"CREATE TABLE {areas} (id BIGINT PRIMARY KEY, name VARCHAR(50) NOT NULL){engine}", NoParameters);
            connection.ExecuteSql($"CREATE TABLE {stations} (id BIGINT PRIMARY KEY, code VARCHAR(8) NOT NULL, area_id BIGINT NULL, FOREIGN KEY (area_id) REFERENCES {areas} (id)){engine}", NoParameters);
            connection.Insert(areas, new Dictionary<string, DatabaseValue> { ["id"] = new(10L), ["name"] = new("North") });
            connection.Insert(areas, new Dictionary<string, DatabaseValue> { ["id"] = new(20L), ["name"] = new("South") });
            connection.Insert(stations, Station(1, "BRI", 10));
            connection.Insert(stations, Station(2, "BTH", 10));
            connection.Insert(stations, Station(3, "GLS", null));
            connection.Insert(stations, Station(4, "CWT", 20));

            TestQueryModel(connection, stations, areas);
            if (driver == "MySQL")
                TestMySqlJoinedEngine(connection, stations, areas + "_myisam");
            RunProgram(driver, source, stations, areas, directory.FullName);
        }
        finally
        {
            try
            {
                connection.ExecuteSql($"DROP TABLE IF EXISTS {stations}", NoParameters);
                connection.ExecuteSql($"DROP TABLE IF EXISTS {areas}", NoParameters);
            }
            finally { directory.Delete(recursive: true); }
        }
    }

    private static IReadOnlyDictionary<string, DatabaseValue> NoParameters { get; } = new Dictionary<string, DatabaseValue>();

    private static Dictionary<string, DatabaseValue> Station(long id, string code, long? area) => new()
    {
        ["id"] = new(id), ["code"] = new(code), ["area_id"] = new(area)
    };

    private static void TestQueryModel(IDatabaseConnection connection, string stations, string areas)
    {
        var original = new DatabaseQuery(stations);
        var aliased = original.Alias("s");
        var joined = aliased.LeftJoin(areas, "a", "s.area_id", "a.id");
        Equal(true, connection.SupportsJoinedQueries);
        Equal(false, original.RequiresJoinedQuerySupport);
        Equal(true, aliased.RequiresJoinedQuerySupport);
        Equal(true, joined.RequiresJoinedQuerySupport);
        Equal(true, original.ProjectAs("id", "alias").RequiresJoinedQuerySupport);
        Equal(0, original.Joins.Count);
        Equal(null, original.BaseAlias);
        Equal(0, aliased.Joins.Count);
        Equal(4L, connection.Count(joined));
        Equal(3L, connection.Count(aliased.InnerJoin(areas, "a", "s.area_id", "a.id")));

        Rejected(() => original.InnerJoin(areas, "a", "s.area_id", "a.id"), "Alias");
        Rejected(() => joined.InnerJoin(areas, "A", "s.area_id", "A.id"), "alias");
        Rejected(() => aliased.InnerJoin(areas, "a", "z.area_id", "a.id"), "alias");
        Rejected(() => aliased.InnerJoin(areas, "a", "s.area_id", "s.id"), "right join");
        Rejected(() => joined.Where("id", "=", new DatabaseValue(1L)), "qualified");
        Rejected(() => joined.Project(["s.id", "a.id"]), "duplicate column names");
        Rejected(() => joined.ProjectAs("s.id", "Key").ProjectAs("a.id", "key"), "duplicate column names");
        Rejected(() => connection.Select(joined), "explicit projection");
        Rejected(() => connection.Delete(joined.AllRows()), "table aliases");
        Rejected(() => connection.Update(aliased.AllRows(), new Dictionary<string, DatabaseValue> { ["code"] = new("XX") }), "table aliases");
        Equal(4L, connection.Count(original));

        // Each component of an aliased column is quoted independently by the dialect.
        const string firstAlias = "base\"`]";
        const string secondAlias = "right\"`]";
        var quoted = original.Alias(firstAlias)
            .InnerJoin(areas, secondAlias, firstAlias + ".area_id", secondAlias + ".id")
            .ProjectAs(firstAlias + ".code", "quoted code\"`]").OrderBy(firstAlias + ".id").Limit(1);
        var row = connection.Select(quoted).Single();
        Equal("quoted code\"`]", row.Columns.Single());
        Equal("BRI", row.Values.Single().Value);
    }

    private static void TestMySqlJoinedEngine(IDatabaseConnection connection, string stations, string nonTransactional)
    {
        bool supportsMyIsam = connection.QuerySql("SHOW ENGINES", NoParameters).Any(row =>
            row.Values[0].Value is string engine && engine.Equals("MyISAM", StringComparison.OrdinalIgnoreCase) &&
            row.Values[1].Value is string support && support is "YES" or "DEFAULT");
        if (!supportsMyIsam)
            return;

        connection.ExecuteSql($"CREATE TABLE {nonTransactional} (id BIGINT PRIMARY KEY) ENGINE=MyISAM", NoParameters);
        try
        {
            var query = new DatabaseQuery(stations).Alias("s").LeftJoin(nonTransactional, "n", "s.id", "n.id");
            Equal(4L, connection.Count(query));
            connection.BeginTransaction();
            try
            {
                Rejected(() => connection.Count(query), "InnoDB");
                Equal(DatabaseTransactionState.Active, connection.TransactionState);
            }
            finally { connection.RollbackTransaction(); }
        }
        finally { connection.ExecuteSql($"DROP TABLE IF EXISTS {nonTransactional}", NoParameters); }
    }

    private static void RunProgram(string driver, string source, string stations, string areas, string directory)
    {
        string path = Path.Combine(directory, "joins.bas");
        string compiled = Path.ChangeExtension(path, ".blc");
        File.WriteAllText(path, Program);
        BasicEngine.CompileFile(path, compiled);
        foreach (string entry in new[] { path, compiled })
        {
            using var input = new StringReader(string.Join("\n", driver, source, stations, areas));
            using var output = new StringWriter();
            BasicEngine.RunFile(entry, output, input);
            Equal("joins conformant\n", output.ToString().ReplaceLineEndings("\n"));
        }
    }

    private static void Equal(object? expected, object? actual)
    {
        if (!Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, received {actual}.");
    }

    private static void Rejected(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected a query rejection mentioning '{message}'.");
    }

    private const string Program = """
        Class StationArea
            Public Id As Integer
            Public Code As String
            Public Area As String?
        End Class
        Sub Check(condition As Boolean, message As String)
            If Not condition Then
                Throw message
            End If
        End Sub
        Dim driver = ReadLine()
        Dim database = New Database(driver, ReadLine())
        Dim stations = ReadLine()
        Dim areas = ReadLine()
        database.Open()
        Dim original = New DBQuery(stations).Alias("s")
        Dim joined = original.LeftJoin(areas, "a", "S.area_id", "A.id")
        Dim projection = joined.ProjectAs("s.id", "Id").ProjectAs("s.code", "Code").ProjectAs("a.name", "Area").OrderBy("s.id")
        Dim mapped = database.Select(Of StationArea[])(projection)
        Check(mapped.Length = 4, "left join row count")
        Check(mapped[0].Code = "BRI" And mapped[0].Area = "North", "joined class mapping")
        Check(mapped[2].Code = "GLS" And mapped[2].Area = Nothing, "left join nullable mapped type")
        Dim missing = joined.WhereNull("a.id")
        Check(database.Count(missing) = 1 And database.Exists(missing), "left join NULL filter")
        Dim labels = New String[2]
        labels[0] = "s.code"
        labels[1] = "a.name"
        Dim raw = database.Select(missing.Project(labels))
        Check(raw.Count = 1 And raw[0]["code"].ToStr() = "GLS" And raw[0]["name"].IsNull, "joined result column labels")
        Dim named = joined.Where("a.name", "=", New DBValue("North"))
        Check(database.Count(named) = 2, "joined filter")
        Check(database.Count(joined.Where("a.name", "=", New DBValue("North' OR 1=1 --"))) = 0, "joined safe parameter")
        Dim page = database.Select(Of List(Of StationArea))(projection.Limit(1, 1))
        Check(page.Count = 1 And page[0].Code = "BTH", "joined sorting and pagination")
        Check(database.Count(projection.Limit(1, 1)) = 1 And Not database.Exists(projection.Limit(0)), "joined paginated count and exists")
        Dim matching = original.InnerJoin(areas, "a", "s.area_id", "a.id")
        Check(database.Count(matching) = 3, "inner join row count")
        Dim chained = matching.InnerJoin(areas, "a2", "a.id", "a2.id")
        Check(database.Count(chained) = 3, "chained join")
        Dim selfJoined = original.InnerJoin(stations, "s2", "s.area_id", "s2.area_id")
        Check(database.Count(selfJoined) = 5, "self join")
        Try
            Transaction
                Dim provisional = New Dictionary(Of String,DBValue)()
                provisional.Add("id", New DBValue(99))
                provisional.Add("code", New DBValue("TMP"))
                provisional.Add("area_id", New DBValue(20))
                database.Insert(stations, provisional)
                Check(database.Count(matching) = 4, "joined provisional transaction count")
                Throw "discard"
            End Transaction
        Catch error
            Check(error.Message = "discard", "transaction exception")
        End Try
        Check(database.Count(matching) = 3, "joined rollback count")
        database.Close()
        Print "joins conformant"
        """;
}
