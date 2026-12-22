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
        string projection = DatabaseQuerySql.Projection(joined, name => "[" + name.Replace("]", "]]") + "]");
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
