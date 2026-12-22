using GeoBasic.Core;

internal static class SqliteDriverTests
{
    internal static void Run()
    {
        using var db = DatabaseDrivers.Open("sqlite", ":memory:");
        Check(db.SupportsTransactions && db.SupportsSavepoints && db.SupportsReturning, "SQLite capabilities");
        Check(db.TransactionState == DatabaseTransactionState.Inactive, "Initial transaction state");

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
