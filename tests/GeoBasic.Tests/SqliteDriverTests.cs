using GeoBasic.Core;

internal static class SqliteDriverTests
{
    internal static void Run()
    {
        using var db = DatabaseDrivers.Open("sqlite", ":memory:");
        Check(db.SupportsTransactions && db.SupportsSavepoints && db.SupportsReturning, "SQLite capabilities");
        Check(db.TransactionState == DatabaseTransactionState.Inactive, "Initial transaction state");

        CheckResultStorage(db);
        CheckProjectionStorage((SqliteDatabaseConnection)db);
        CheckBatchShapes(db);

        db.ExecuteSql("CREATE TABLE \"order\" (\"id\" INTEGER PRIMARY KEY, \"value\" TEXT, \"payload\" BLOB)",
            new Dictionary<string, DatabaseValue>());
        Check(db.Tables().SequenceEqual(new[] { "order" }), "Table metadata");
        Check(db.Columns("order").SequenceEqual(new[] { "id", "value", "payload" }), "Column metadata");

        var bytes = new byte[] { 0, 17, 255 };
        var payload = new DatabaseValue(bytes);
        bytes[0] = 99;
        var data = new Dictionary<string, DatabaseValue>
        {
            ["value"] = new("'); DELETE FROM \"order\"; --"),
            ["payload"] = payload
        };
        var inserted = db.InsertReturning("order", data, new[] { "id", "value", "payload" });
        Check(inserted.Count == 1 && (long)inserted[0].Values[0].Value! == 1, "Generated key");
        Check((string)inserted[0].Values[1].Value! == "'); DELETE FROM \"order\"; --", "Bound text preserved");
        var returned = (byte[])inserted[0].Values[2].Value!;
        Check(returned.SequenceEqual(new byte[] { 0, 17, 255 }), "Blob preserved");
        returned[1] = 99;
        Check(((byte[])inserted[0].Values[2].Value!)[1] == 17, "Blob access is defensive");
        var matching = db.QuerySql("SELECT id FROM \"order\" WHERE value = @input",
            new Dictionary<string, DatabaseValue> { ["input"] = data["value"] });
        Check(matching.Count == 1, "Named raw SQL parameter");
        AssertRejected(() => db.ExecuteSql("BEGIN", new Dictionary<string, DatabaseValue>()),
            "Raw transaction control rejected");
        Check(db.TransactionState == DatabaseTransactionState.Inactive, "Raw SQL leaves transaction state unchanged");

        db.BeginTransaction();
        Check(db.TransactionState == DatabaseTransactionState.Active, "Begin transaction state");
        AssertRejected(() => db.QuerySql("SELECT id FROM \"order\"", new Dictionary<string, DatabaseValue>()),
            "Raw SQL rejected in transaction");
        db.Insert("order", new Dictionary<string, DatabaseValue> { ["value"] = new(null) });
        db.Savepoint("nested\"; quoted");
        db.Update(new DatabaseQuery("order").Where("id", "=", new(1L)),
            new Dictionary<string, DatabaseValue> { ["value"] = new("updated") });
        db.RollbackToSavepoint("nested\"; quoted");
        db.ReleaseSavepoint("nested\"; quoted");
        Check(db.Count(new DatabaseQuery("order")) == 2, "Savepoint rollback preserves parent");
        Check(db.Select(new DatabaseQuery("order").WhereNull("value")).Count == 1, "NULL predicate");
        var secondRow = new DatabaseQuery("order").Project(new[] { "id" }).OrderBy("id").Limit(1L, 1L);
        Check(db.Count(secondRow) == 1 && db.Exists(secondRow), "Count and Exists respect pagination");
        Check((long)db.Select(secondRow)[0].Values[0].Value! == 2L, "Projection and pagination");
        db.RollbackTransaction();
        Check(db.TransactionState == DatabaseTransactionState.Inactive, "Rollback transaction state");
        Check(db.Count(new DatabaseQuery("order")) == 1, "Rollback restores rows");

        bool unsafeDeleteRejected = false;
        try { db.Delete(new DatabaseQuery("order")); }
        catch (InvalidOperationException) { unsafeDeleteRejected = true; }
        Check(unsafeDeleteRejected, "Unfiltered deletion rejected");
        var unknownColumn = new DatabaseQuery("order").Where("typo", "=", new("typo"));
        AssertRejected(() => db.Select(unknownColumn), "Unknown filter column rejected");
        AssertRejected(() => db.Update(unknownColumn, new Dictionary<string, DatabaseValue> { ["value"] = new("unsafe") }),
            "Unknown filter column cannot cause unfiltered update");
        AssertRejected(() => db.Delete(unknownColumn), "Unknown filter column cannot cause unfiltered deletion");
        AssertRejected(() => db.Select(new DatabaseQuery("order").Project(new[] { "typo" })), "Unknown projection rejected");
        AssertRejected(() => db.Select(new DatabaseQuery("order").OrderBy("typo")), "Unknown order column rejected");
        AssertRejected(() => db.InsertReturning("order", data, new[] { "typo" }), "Unknown returning column rejected");
        AssertRejected(() => db.QuerySql("SELECT \"typo\" FROM \"order\"", new Dictionary<string, DatabaseValue>()),
            "Raw SQL uses strict double-quoted identifiers");
        Check(db.Count(new DatabaseQuery("order")) == 1, "Unknown column errors leave rows intact");
        Check((string)db.Select(new DatabaseQuery("order"))[0].Values[1].Value! == (string)data["value"].Value!,
            "Unknown filter leaves row data intact");
        Check(db.Delete(new DatabaseQuery("order").AllRows()) == 1, "Explicit AllRows");
        Check(!db.Exists(new DatabaseQuery("order")), "Existence after deletion");

        db.ExecuteSql("CREATE TABLE parent (id INTEGER PRIMARY KEY); CREATE TABLE child (parent_id INTEGER REFERENCES parent(id) DEFERRABLE INITIALLY DEFERRED)",
            new Dictionary<string, DatabaseValue>());
        db.BeginTransaction();
        db.Insert("child", new Dictionary<string, DatabaseValue> { ["parent_id"] = new(123L) });
        AssertRejected(db.CommitTransaction, "Deferred foreign key violation rejects commit");
        Check(db.TransactionState == DatabaseTransactionState.Active, "Failed commit retains actual active state");
        db.RollbackTransaction();
        Check(db.TransactionState == DatabaseTransactionState.Inactive && db.Count(new DatabaseQuery("child")) == 0,
            "Rollback after rejected commit");

        db.ExecuteSql("CREATE TABLE aborting (id INTEGER UNIQUE ON CONFLICT ROLLBACK)",
            new Dictionary<string, DatabaseValue>());
        db.Insert("aborting", new Dictionary<string, DatabaseValue> { ["id"] = new(1L) });
        db.BeginTransaction();
        db.Insert("aborting", new Dictionary<string, DatabaseValue> { ["id"] = new(2L) });
        AssertRejected(() => db.Insert("aborting", new Dictionary<string, DatabaseValue> { ["id"] = new(1L) }),
            "SQLite conflict rolls back the transaction");
        Check(db.TransactionState == DatabaseTransactionState.Inactive, "Automatic rollback reports actual inactive state");
        db.RollbackTransaction();
        db.BeginTransaction();
        Check(db.Count(new DatabaseQuery("aborting")) == 1, "Driver recovers from automatic rollback");
        db.CommitTransaction();
        Check(db.TransactionState == DatabaseTransactionState.Inactive, "Successful commit");

        CheckFileSource();
    }

    private static void CheckResultStorage(IDatabaseConnection db)
    {
        var rows = db.QuerySql("SELECT 1 AS number, X'0011' AS payload UNION ALL SELECT 2, X'FF'",
            new Dictionary<string, DatabaseValue>());
        Check(rows.Count == 2 && ReferenceEquals(rows[0].Columns, rows[1].Columns),
            "Native result rows share their immutable column names");
        Check(!ReferenceEquals(rows[0].Values, rows[1].Values) &&
            (long)rows[0].Values[0].Value! == 1 && (long)rows[1].Values[0].Value! == 2,
            "Each result row retains its own values");
        Check(((IList<string>)rows[0].Columns).IsReadOnly && ((IList<DatabaseValue>)rows[0].Values).IsReadOnly,
            "Shared column names and owned row values are read-only");
        var bytes = (byte[])rows[0].Values[1].Value!;
        bytes[0] = 99;
        Check(((byte[])rows[0].Values[1].Value!)[0] == 0,
            "Native materialisation still protects binary values");

        string[] columns = ["original"];
        DatabaseValue[] values = [new(1L)];
        var externalRow = new DatabaseRow(columns, values);
        columns[0] = "changed";
        values[0] = new(2L);
        Check(externalRow.Columns[0] == "original" && (long)externalRow.Values[0].Value! == 1,
            "Public row constructor defensively copies external storage");
    }

    private static void CheckProjectionStorage(SqliteDatabaseConnection db)
    {
        var parameters = new Dictionary<string, DatabaseValue>();
        db.ExecuteSql("CREATE TEMP TABLE projection_storage (id INTEGER, scalar); " +
            "INSERT INTO projection_storage VALUES (1, 41), (2, 2.5), (3, 'text'), (4, NULL), (5, X'0011')",
            parameters);
        var query = new DatabaseQuery("projection_storage").OrderBy("id");
        var rows = db.Select(query);
        var projected = db.SelectForProjection(query);
        string[] kinds = ["Integer", "Double", "String", "Null", "Blob"];
        Check(rows.Count == kinds.Length && projected.Count == kinds.Length &&
            ReferenceEquals(projected[0].Columns, projected[1].Columns),
            "Typed projection owns the complete result and shares immutable column names");
        for (int i = 0; i < kinds.Length; i++)
        {
            var raw = projected[i].ReadScalar(1);
            Check(rows[i].Values[1].Kind == kinds[i] && DatabaseValue.KindOf(raw) == kinds[i] &&
                (long)projected[i].ReadScalar(0)! == i + 1L, "Dynamic SQLite storage classes and row order");
            Check(raw is byte[] blob
                ? blob.SequenceEqual((byte[])rows[i].Values[1].Value!)
                : Equals(raw, rows[i].Values[1].Value), "Native and deferred scalar values match");
        }
        var binary = (byte[])projected[4].ReadScalar(1)!;
        binary[0] = 99;
        var values = projected[4].Values;
        Check(ReferenceEquals(values, projected[4].Values) &&
            ReferenceEquals(values[1], projected[4].Values[1]) &&
            ((IList<DatabaseValue>)values).IsReadOnly &&
            ((byte[])values[1].Value!)[0] == 0,
            "Deferred values publish stable immutable wrappers and protect binary storage");
        var published = (byte[])values[1].Value!;
        published[0] = 100;
        Check(((byte[])projected[4].ReadScalar(1)!)[0] == 0,
            "Projected values remain detached from public binary reads");

        var rawRows = db.QuerySqlForProjection("SELECT scalar FROM projection_storage WHERE id = @id",
            new Dictionary<string, DatabaseValue> { ["id"] = new(3L) });
        Check(rawRows.Count == 1 && (string)rawRows[0].ReadScalar(0)! == "text",
            "Raw SQL projection preserves named parameter binding");
        AssertRejected(() => db.QuerySqlForProjection("BEGIN", parameters), "Raw SQL projection still rejects transaction control");
        db.BeginTransaction();
        try
        {
            AssertRejected(() => db.QuerySqlForProjection("SELECT scalar FROM projection_storage", parameters),
                "Raw SQL projection is unavailable in a managed transaction");
            Check(db.SelectForProjection(query).Count == kinds.Length &&
                db.TransactionState == DatabaseTransactionState.Active,
                "Portable typed selection respects the active transaction");
        }
        finally { db.RollbackTransaction(); }

        db.ExecuteSql("INSERT INTO projection_storage VALUES (6, 1e999)", parameters);
        AssertRejected(() => db.Select(query), "Native reading still rejects non-finite doubles");
        AssertRejected(() => db.SelectForProjection(query), "Typed projection eagerly rejects later invalid scalars");
        AssertRejected(() => db.QuerySqlForProjection("SELECT scalar FROM projection_storage ORDER BY id", parameters),
            "Raw SQL projection eagerly rejects later invalid scalars");
        Check(db.Count(query) == 6 && db.TransactionState == DatabaseTransactionState.Inactive,
            "Projection errors close the reader and leave the connection usable");
    }

    private static void CheckBatchShapes(IDatabaseConnection db)
    {
        db.ExecuteSql("CREATE TEMP TABLE batch_shapes (id INTEGER PRIMARY KEY, a, b DEFAULT 'default')",
            new Dictionary<string, DatabaseValue>());
        var batch = (IDatabaseBatchInsertConnection)db;
        IReadOnlyDictionary<string, DatabaseValue>[] rows =
        [
            new Dictionary<string, DatabaseValue> { ["a"] = new(7L), ["b"] = new("one") },
            new Dictionary<string, DatabaseValue> { ["a"] = new(8L), ["b"] = new("two") },
            new Dictionary<string, DatabaseValue> { ["b"] = new("reordered"), ["a"] = new(9L) },
            new Dictionary<string, DatabaseValue> { ["b"] = new("different type"), ["a"] = new("text") },
            new Dictionary<string, DatabaseValue> { ["a"] = new(null) },
            new Dictionary<string, DatabaseValue>()
        ];
        Check(batch.InsertMany("batch_shapes", rows, CancellationToken.None) == rows.Length,
            "Batch inserts accept repeated and changed column orders, parameter kinds, and default values");
        var inserted = db.QuerySql("SELECT a,b FROM batch_shapes ORDER BY id", new Dictionary<string, DatabaseValue>());
        Check(inserted.Count == rows.Length && (long)inserted[0].Values[0].Value! == 7 &&
            (long)inserted[1].Values[0].Value! == 8 && (long)inserted[2].Values[0].Value! == 9 &&
            (string)inserted[2].Values[1].Value! == "reordered" && (string)inserted[3].Values[0].Value! == "text" &&
            inserted[4].Values[0].Value is null && (string)inserted[5].Values[1].Value! == "default",
            "Batch command reuse binds the correct values and does not retain previous parameters");
        AssertRejected(() => batch.InsertMany("batch_shapes", [new Dictionary<string, DatabaseValue>
            { ["a"] = new(1L), ["A"] = new(2L) }], CancellationToken.None), "Duplicate batch columns are rejected");
    }

    private static void CheckFileSource()
    {
        string file = Path.Combine(Path.GetTempPath(), $"geobasic=db-{Guid.NewGuid():N}.sqlite");
        try
        {
            using (var db = DatabaseDrivers.Open("SQLite", file))
            {
                db.ExecuteSql("CREATE TABLE stations (code TEXT)", new Dictionary<string, DatabaseValue>());
                db.Insert("stations", new Dictionary<string, DatabaseValue> { ["code"] = new("BRI") });
            }
            using (var db = DatabaseDrivers.Open("SQLite", $"Data Source=\"{file}\";Mode=ReadOnly"))
                Check(db.Exists(new DatabaseQuery("stations").Where("code", "=", new("BRI"))), "File source persistence");
        }
        finally { File.Delete(file); }
    }

    private static void AssertRejected(Action action, string message)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { return; }
        throw new InvalidOperationException(message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
