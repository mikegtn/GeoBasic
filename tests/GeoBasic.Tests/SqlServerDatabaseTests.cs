using System.Data;
using System.Reflection;
using GeoBasic.Core;
using Microsoft.Data.SqlClient;

internal static class SqlServerDatabaseTests
{
    public static void Dialect()
    {
        using var db = new SqlServerDatabaseConnection(new SqlConnection(), 30);
        var query = new DatabaseQuery("order]")
            .Where("name]", "=", new DatabaseValue("x' OR 1=1"))
            .OrderBy("id", true).Limit(2, 1);
        var parameters = new List<DatabaseValue>();
        string sql = Call<string>(db, "SelectSql", query, "[id]", parameters);
        Equal("SELECT [id] FROM [order]]] WHERE [name]]] = @p0 ORDER BY [id] DESC OFFSET @p1 ROWS FETCH NEXT @p2 ROWS ONLY", sql);
        Equal("x' OR 1=1", parameters[0].Value);
        Equal(1L, parameters[1].Value);
        Equal(2L, parameters[2].Value);

        parameters.Clear();
        var empty = query.Limit(0, 7);
        string inner = Call<string>(db, "SelectSql", empty, "1", parameters);
        Equal("SELECT TOP (0) 1 AS [geobasic_row] FROM [order]]] WHERE [name]]] = @p0", inner);
        Equal($"SELECT COUNT_BIG(*) FROM ({inner}) AS [geobasic_count]", Call<string>(db, "CountSql", inner));
        Equal($"SELECT CASE WHEN EXISTS ({inner}) THEN 1 ELSE 0 END", Call<string>(db, "ExistsSql", inner));
        Equal(1, parameters.Count);

        parameters.Clear();
        Equal("SELECT [id] FROM [stations] ORDER BY (SELECT NULL) OFFSET @p0 ROWS FETCH NEXT @p1 ROWS ONLY",
            Call<string>(db, "SelectSql", new DatabaseQuery("stations").Limit(1), "[id]", parameters));
        Equal(0L, parameters[0].Value);
        Equal(1L, parameters[1].Value);

        parameters.Clear();
        var joined = new DatabaseQuery("stations").Alias("s").LeftJoin("areas", "a", "s.area_id", "a.id")
            .Where("a.name", "=", new DatabaseValue("North")).OrderBy("s.id", true).Limit(2, 1)
            .ProjectAs("s.code", "Code").ProjectAs("a.name", "Area");
        string projection = DatabaseQuerySql.Projection(joined, DatabaseSchemaProvider.SQLServer,
            name => "[" + name.Replace("]", "]]") + "]", parameters);
        Equal("[s].[code] AS [Code], [a].[name] AS [Area]", projection);
        string joinedSql = Call<string>(db, "SelectSql", joined, projection, parameters);
        Equal("SELECT [s].[code] AS [Code], [a].[name] AS [Area] FROM [stations] AS [s] LEFT JOIN [areas] AS [a] ON [s].[area_id] = [a].[id] WHERE [a].[name] = @p0 ORDER BY [s].[id] DESC OFFSET @p1 ROWS FETCH NEXT @p2 ROWS ONLY", joinedSql);
        Equal("North", parameters[0].Value);
        Equal(1L, parameters[1].Value);
        Equal(2L, parameters[2].Value);

        parameters.Clear();
        string joinedCount = Call<string>(db, "SelectSql", joined, "1", parameters);
        Equal("SELECT 1 AS [geobasic_row] FROM [stations] AS [s] LEFT JOIN [areas] AS [a] ON [s].[area_id] = [a].[id] WHERE [a].[name] = @p0 ORDER BY [s].[id] DESC OFFSET @p1 ROWS FETCH NEXT @p2 ROWS ONLY", joinedCount);
        Equal($"SELECT COUNT_BIG(*) FROM ({joinedCount}) AS [geobasic_count]", Call<string>(db, "CountSql", joinedCount));

        parameters.Clear();
        string joinedZero = Call<string>(db, "SelectSql", joined.Limit(0), "1", parameters);
        Equal("SELECT TOP (0) 1 AS [geobasic_row] FROM [stations] AS [s] LEFT JOIN [areas] AS [a] ON [s].[area_id] = [a].[id] WHERE [a].[name] = @p0", joinedZero);
        Equal($"SELECT CASE WHEN EXISTS ({joinedZero}) THEN 1 ELSE 0 END", Call<string>(db, "ExistsSql", joinedZero));

        parameters.Clear();
        var amount = DatabaseExpression.Column("amount");
        var grouped = new DatabaseQuery("tickets").Project(["area"])
            .Aggregate("COUNT", "*", "Rows")
            .ProjectAs(amount.Aggregate("AVG", true), "Mean")
            .GroupBy("area").Having(amount.Aggregate("SUM").Compare(">=", new DatabaseValue(8L)))
            .OrderBy(amount.Aggregate("SUM"), true).Limit(3);
        string groupedProjection = DatabaseQuerySql.Projection(grouped, DatabaseSchemaProvider.SQLServer,
            name => "[" + name.Replace("]", "]]") + "]", parameters);
        string groupedSql = Call<string>(db, "SelectSql", grouped, groupedProjection, parameters);
        Equal("SELECT [area], COUNT_BIG(*) AS [Rows], (CAST(SUM(DISTINCT [amount]) AS FLOAT(53)) / NULLIF(COUNT_BIG(DISTINCT [amount]), 0)) AS [Mean] FROM [tickets] GROUP BY [area] HAVING (SUM([amount]) >= @p0) ORDER BY SUM([amount]) DESC OFFSET @p1 ROWS FETCH NEXT @p2 ROWS ONLY", groupedSql);
        Equal(8L, parameters[0].Value);
        Equal(0L, parameters[1].Value);
        Equal(3L, parameters[2].Value);

        parameters.Clear();
        var aggregate = new DatabaseQuery("tickets").Aggregate("SUM", "amount", "Total");
        Equal("SELECT COUNT_BIG(*) AS [geobasic_row] FROM [tickets]",
            Call<string>(db, "SelectSql", aggregate, "1", parameters));

        parameters.Clear();
        var cte = new DatabaseQuery("qualified").With("qualified", new DatabaseQuery("tickets")
                .ProjectAs("fare", "Fare").Where("fare", ">", new DatabaseValue(8L)))
            .ProjectAs("Fare", "Value").Where("Fare", "<", new DatabaseValue(42L)).OrderBy("Fare").Limit(2);
        string Quote(string name) => "[" + name.Replace("]", "]]") + "]";
        string cteCount = DatabaseQuerySql.Read(cte, DatabaseSchemaProvider.SQLServer, Quote, parameters,
            innerQuery => Call<string>(db, "CountSql", innerQuery));
        Equal("WITH [qualified] AS (SELECT [tickets].[fare] AS [Fare] FROM [tickets] WHERE [tickets].[fare] > @p0) SELECT COUNT_BIG(*) FROM (SELECT 1 AS [geobasic_row] FROM [qualified] WHERE [qualified].[Fare] < @p1 ORDER BY [qualified].[Fare] ASC OFFSET @p2 ROWS FETCH NEXT @p3 ROWS ONLY) AS [geobasic_count]", cteCount);
        Equal(8L, parameters[0].Value);
        Equal(42L, parameters[1].Value);
        Equal(0L, parameters[2].Value);
        Equal(2L, parameters[3].Value);

        parameters.Clear();
        var compound = new DatabaseQuery("station_a").ProjectAs("id", "Value")
            .Where("id", ">", new DatabaseValue(1L))
            .UnionAll(new DatabaseQuery("station_b").ProjectAs("id", "AnotherName")
                .Where("id", "<", new DatabaseValue(8L)).Limit(2))
            .Except(new DatabaseQuery("station_c").Project(["id"]).Where("id", "=", new DatabaseValue(4L)))
            .OrderBy("Value", true).Limit(3, 1);
        string compoundSql = DatabaseQuerySql.Read(compound, DatabaseSchemaProvider.SQLServer, Quote, parameters,
            innerQuery => Call<string>(db, "CountSql", innerQuery));
        Equal(true, compoundSql.StartsWith("SELECT COUNT_BIG(*) FROM (SELECT * FROM (SELECT * FROM (SELECT [station_a].[id] AS [Value]", StringComparison.Ordinal));
        Equal(true, compoundSql.Contains("UNION ALL SELECT * FROM (SELECT [station_b].[id] AS [AnotherName] FROM [station_b] WHERE [station_b].[id] < @p1 ORDER BY (SELECT NULL) OFFSET @p2 ROWS FETCH NEXT @p3 ROWS ONLY)", StringComparison.Ordinal));
        Equal(true, compoundSql.Contains("EXCEPT SELECT [station_c].[id] FROM [station_c] WHERE [station_c].[id] = @p4", StringComparison.Ordinal));
        Equal(true, compoundSql.EndsWith("ORDER BY [Value] DESC OFFSET @p5 ROWS FETCH NEXT @p6 ROWS ONLY) AS [geobasic_count]", StringComparison.Ordinal));
        Equal(true, parameters.Select(parameter => parameter.Value).SequenceEqual(new object[] { 1L, 8L, 0L, 2L, 4L, 1L, 3L }));

        parameters.Clear();
        var orderedWindow = new DatabaseWindow().PartitionBy("area").OrderBy("id");
        var framedWindow = orderedWindow.RowsBetween(null, 0);
        var windows = new DatabaseQuery("tickets").Project(["id"])
            .Window("ROW_NUMBER", "*", "RowNo", orderedWindow)
            .ProjectAs(DatabaseExpression.Column("fare").Aggregate("AVG").Over(framedWindow), "Mean")
            .Window("COUNT", "*", "TotalRows", framedWindow)
            .Window("LAG", "fare", "Previous", orderedWindow, 1, new DatabaseValue(-1L));
        string windowSql = DatabaseQuerySql.Read(windows, DatabaseSchemaProvider.SQLServer, Quote, parameters);
        Equal("SELECT [id], ROW_NUMBER() OVER (PARTITION BY [area] ORDER BY [id] ASC) AS [RowNo], AVG(CAST([fare] AS FLOAT(53))) OVER (PARTITION BY [area] ORDER BY [id] ASC ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS [Mean], COUNT_BIG(*) OVER (PARTITION BY [area] ORDER BY [id] ASC ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS [TotalRows], LAG([fare], 1, @p0) OVER (PARTITION BY [area] ORDER BY [id] ASC) AS [Previous] FROM [tickets]", windowSql);
        Equal(-1L, parameters.Single().Value);

        parameters.Clear();
        var windowPage = windows.OrderBy("Previous").Limit(2);
        Equal(true, DatabaseQuerySql.Read(windowPage, DatabaseSchemaProvider.SQLServer, Quote, parameters)
            .EndsWith("ORDER BY [Previous] ASC OFFSET @p1 ROWS FETCH NEXT @p2 ROWS ONLY", StringComparison.Ordinal));
        parameters.Clear();
        string countedWindow = DatabaseQuerySql.Read(windowPage, DatabaseSchemaProvider.SQLServer, Quote, parameters,
            innerQuery => Call<string>(db, "CountSql", innerQuery));
        Equal("SELECT COUNT_BIG(*) FROM (SELECT 1 AS [geobasic_row] FROM [tickets] ORDER BY LAG([tickets].[fare], 1, @p0) OVER (PARTITION BY [tickets].[area] ORDER BY [tickets].[id] ASC) ASC OFFSET @p1 ROWS FETCH NEXT @p2 ROWS ONLY) AS [geobasic_count]", countedWindow);
        Equal(true, parameters.Select(parameter => parameter.Value).SequenceEqual(new object[] { -1L, 0L, 2L }));

        var data = new Dictionary<string, DatabaseValue> { ["name]"] = new("A") };
        string[] returning = ["id", "name]"];
        parameters.Clear();
        Equal("INSERT INTO [order]]] ([name]]]) OUTPUT INSERTED.[id] AS [id], INSERTED.[name]]] AS [name]]] VALUES (@p0)",
            Call<string>(db, "InsertSql", "order]", data, parameters, returning));
        Equal("A", parameters.Single().Value);
        parameters.Clear();
        data.Clear();
        Equal("INSERT INTO [order]]] OUTPUT INSERTED.[id] AS [id], INSERTED.[name]]] AS [name]]] DEFAULT VALUES",
            Call<string>(db, "InsertSql", "order]", data, parameters, returning));
        Equal(0, parameters.Count);

        var parameter = new SqlParameter();
        var duration = TimeSpan.FromDays(-2.5);
        Call<object?>(db, "BindParameter", parameter, new DatabaseValue(duration));
        Equal("-2.12:00:00", parameter.Value);
        Equal(SqlDbType.NVarChar, parameter.SqlDbType);
        Equal(DatabaseTransactionState.Unknown, db.TransactionState);
    }

    // Optional live tests exercise SQL Server-specific behaviour in addition
    // to the common GeoBasic source and bytecode conformance program.
    public static void Run(string source)
    {
        using var db = new SqlServerDatabaseDriver().Open(source);
        string table = "geobasic_sqlserver_" + Guid.NewGuid().ToString("N");
        string quoted = "[" + table + "]";
        db.ExecuteSql($"CREATE TABLE {quoted} ([id] BIGINT IDENTITY(1,1) PRIMARY KEY, [name] NVARCHAR(80) UNIQUE, [duration] NVARCHAR(32), [payload] VARBINARY(MAX), [created] DATETIMEOFFSET(7), [active] BIT)",
            new Dictionary<string, DatabaseValue>());
        try
        {
            var duration = TimeSpan.FromDays(-3);
            var created = new DateTimeOffset(2026, 4, 4, 13, 10, 12, TimeSpan.Zero);
            byte[] payload = [1, 128, 255];
            var data = new Dictionary<string, DatabaseValue>
            {
                ["Name"] = new("initial"), ["Duration"] = new(duration),
                ["Payload"] = new(payload), ["Created"] = new(created), ["Active"] = new(true)
            };
            var row = db.InsertReturning(table.ToUpperInvariant(), data, ["ID", "Duration", "Payload", "Created", "Active"]).Single();
            long identifier = (long)row.Values[0].Value!;
            Equal(1L, identifier);
            Equal(duration.ToString("c"), row.Values[1].Value);
            Equal(true, payload.SequenceEqual((byte[])row.Values[2].Value!));
            Equal(created, row.Values[3].Value);
            Equal(true, row.Values[4].Value);

            var all = new DatabaseQuery(table).OrderBy("ID");
            db.BeginTransaction();
            db.Savepoint("geobasic_test");
            Equal(1L, db.Insert(table, new Dictionary<string, DatabaseValue> { ["Name"] = new("provisional") }));
            try
            {
                db.Insert(table, new Dictionary<string, DatabaseValue> { ["Name"] = new("provisional") });
                throw new InvalidOperationException("SQL Server did not reject duplicate key.");
            }
            catch (SqlException) { }
            Equal(DatabaseTransactionState.Active, db.TransactionState);
            db.RollbackToSavepoint("geobasic_test");
            db.ReleaseSavepoint("geobasic_test");
            Equal(1L, db.Insert(table, new Dictionary<string, DatabaseValue> { ["Name"] = new("committed") }));
            db.CommitTransaction();
            Equal(DatabaseTransactionState.Inactive, db.TransactionState);
            Equal(2L, db.Count(all));
            Equal(0L, db.Count(all.Limit(0)));
            Equal(false, db.Exists(all.Limit(0)));
            Equal("committed", db.Select(all.Project(["Name"]).Limit(1, 1)).Single().Values[0].Value);
        }
        finally
        {
            if (db.TransactionState != DatabaseTransactionState.Inactive)
                db.RollbackTransaction();
            db.ExecuteSql($"DROP TABLE {quoted}", new Dictionary<string, DatabaseValue>());
        }

        TestDistinctAverage(db, table + "_average");
        TestAnalyticQuery(db, table + "_analytic");
    }

    private static void TestAnalyticQuery(IDatabaseConnection db, string table)
    {
        string quoted = "[" + table + "]";
        var noParameters = new Dictionary<string, DatabaseValue>();
        db.ExecuteSql($"CREATE TABLE {quoted} ([amount] BIGINT NOT NULL)", noParameters);
        try
        {
            foreach (long amount in new long[] { 1, 2, 3 })
                db.Insert(table, new Dictionary<string, DatabaseValue> { ["amount"] = new(amount) });
            var window = new DatabaseWindow().OrderBy("amount").RowsBetween(null, 0);
            var totals = new DatabaseQuery(table).Project(["amount"])
                .Window("SUM", "amount", "Total", window)
                .Window("AVG", "amount", "Mean", window)
                .Window("COUNT", "*", "Rows", window);
            var analytic = new DatabaseQuery("totals").With("totals", totals).OrderBy("amount");
            var rows = db.Select(analytic);
            Equal(3L, db.Count(analytic));
            Equal(true, db.Exists(analytic));
            Equal(3L, rows[1].Values[1].Value);
            Equal(1.5d, rows[1].Values[2].Value);
            Equal(2L, rows[1].Values[3].Value);
        }
        finally { db.ExecuteSql($"DROP TABLE {quoted}", noParameters); }
    }

    private static void TestDistinctAverage(IDatabaseConnection db, string table)
    {
        string quoted = "[" + table + "]";
        var noParameters = new Dictionary<string, DatabaseValue>();
        db.ExecuteSql($"CREATE TABLE {quoted} ([amount] BIGINT NOT NULL)", noParameters);
        try
        {
            foreach (long amount in new long[] { 0, 9007199254740992, 9007199254740993, 9007199254740993 })
                db.Insert(table, new Dictionary<string, DatabaseValue> { ["amount"] = new(amount) });
            var row = db.Select(new DatabaseQuery(table).Aggregate("AVG", "amount", "Mean", distinct: true)).Single();
            double expected = (double)(18014398509481985m / 3m);
            Equal(true, Math.Abs((double)row.Values.Single().Value! - expected) <= 1.0);
        }
        finally { db.ExecuteSql($"DROP TABLE {quoted}", noParameters); }
    }

    private static T Call<T>(SqlServerDatabaseConnection db, string method, params object?[] arguments) =>
        (T)typeof(SqlServerDatabaseConnection).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(db, arguments)!;

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, received {actual}.");
    }
}
